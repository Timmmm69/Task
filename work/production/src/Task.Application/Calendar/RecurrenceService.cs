using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Task.Domain;
using Task.Domain.Recurrence;

namespace Task.Application.Calendar;

/// <summary>Series and generated tasks change in one durable, tenant-scoped transaction.</summary>
public sealed class RecurrenceService(IRecurrenceStore store)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public IReadOnlyList<RecurrenceRecord> List(Guid organizationId, Guid? actorId = null) => store.List(organizationId, actorId);
    public RecurrenceRecord Get(Guid organizationId, Guid id, Guid? actorId = null) =>
        actorId is { } actor && !store.CanAccess(organizationId, id, actor) ? throw Missing() : store.Get(organizationId, id) ?? throw Missing();
    public IReadOnlyList<RecurrenceOccurrenceDetails> GetOccurrences(Guid organizationId, Guid id, Guid? actorId = null)
    {
        _ = Get(organizationId, id, actorId);
        return store.GetOccurrences(organizationId, id, actorId)
            .Select(o => o with { Template = o.Template is { } template ? PublicTemplate(template) : null }).ToArray();
    }

    // Related data is read through the task workspace. In particular, catalog visibility
    // can change between a write and its replay, and the deadline preference is private.
    private static RecurrenceTemplateData PublicTemplate(RecurrenceTemplateData template) => template with
    {
        ChecklistSteps = null,
        CatalogItemIds = null,
        DeadlineReminderOffsetMinutes = null
    };

    public static object ToResponse(RecurrenceRecord record)
    {
        var definition = record.Definition with { Template = PublicTemplate(record.Definition.Template) };
        var response = JsonSerializer.SerializeToNode(definition, JsonOptions)!.AsObject();
        response["id"] = record.Id;
        response["organizationId"] = record.OrganizationId;
        response["version"] = record.Version;
        response["createdAt"] = record.CreatedAt.UtcDateTime;
        response["updatedAt"] = record.UpdatedAt.UtcDateTime;
        return response;
    }

    public RecurrenceReply Create(Guid org, Guid actor, string key, string body)
    {
        var id = Guid.NewGuid();
        return Execute(org, actor, id, "create", key, body, (current, tx) =>
        {
            var definition = ParseDefinition(body);
            if (definition.Edit != null || definition.SourceTaskVersion != null && definition.SourceTaskId == null)
                throw Invalid("Invalid source or edit.");
            var sourceId = definition.SourceTaskId;
            var sourceVersion = definition.SourceTaskVersion;
            if (definition.Status is not ("active" or "paused")) throw Invalid("A new series must be active or paused.");
            if (definition.Template.CatalogItemIds is not null || definition.Template.DeadlineReminderOffsetMinutes is not null)
                throw Invalid("Catalog links and private reminder preferences must come from an existing task.");
            if (definition.SourceTaskId is { } source)
            {
                definition = definition with
                {
                    Template = tx.CaptureTaskTemplate(source, definition.Template, definition.MonthOnly),
                    SourceTaskId = null,
                    SourceTaskVersion = null
                };
                definition.Validate();
            }
            if (definition.Template.AuthorUserId != actor) throw Invalid("The author of a new series must be the authenticated user.");
            if (definition.NextGenerationDate is not null && definition.NextGenerationDate != definition.OccurrenceStartDate)
                throw Invalid("The generation cursor is managed by the server.");
            var now = DateTimeOffset.UtcNow;
            var record = new RecurrenceRecord(id, org, 1, now, now, actor,
                definition with { NextGenerationDate = definition.OccurrenceStartDate });
            tx.SaveSeries(record);
            if (sourceId is { } initial && sourceVersion is { } expected)
            {
                var original = tx.GetTask(initial) ?? throw Missing();
                var day = definition.OccurrenceStartDate;
                if (original.Metadata.Version != expected || original.WorkStatus is TaskWorkStatus.Cancelled or TaskWorkStatus.Completed || original.Content.ScheduledDate != day
                    || original.Metadata.LifecycleState != EntityLifecycleState.Active) throw Conflict();
                tx.RequireEditable(initial, adopting: true);
                var first = RepeatPattern.From(definition).Preview().FirstOrDefault();
                if (first == default || definition.Plan == null) throw Invalid("Choose a matching day for the task.");
                if (first != day)
                {
                    var schedule = Schedule(definition, PreviewDate(definition, first));
                    original = original.UpdateEditableFields(actor, now, null, null,
                        new(true, schedule.StartsAtUtc), new(true, schedule.DeadlineUtc),
                        OccurrenceContent(definition, first, original.Content), resolvedRecurrence: true);
                    tx.SaveTask(original, checked((int)expected));
                }
                tx.SaveOccurrence(new(first, initial, GeneratedTaskVersion: original.Metadata.Version, Template: definition.Template));
            }
            if (definition.Status == "active")
            {
                var through = AddDaysClamped(definition.OccurrenceStartDate, 62);
                record = Materialize(record, actor, through, tx, out _);
                tx.SaveSeries(record);
            }
            return Reply(record, 201);
        });
    }

    public RecurrenceReply Patch(Guid org, Guid actor, Guid id, long version, string key, string body) =>
        Execute(org, actor, id, "patch", key, body + version, (current, tx) =>
        {
            var record = RequireVersion(current, version);
            if (record.Definition.Status is "cancelled" or "completed") throw Invalid("A terminal series cannot be edited.");
            var patch = JsonNode.Parse(body) as JsonObject ?? throw Invalid("Expected a JSON object.");
            if (patch.Count == 0 || patch.ContainsKey("nextGenerationDate")) throw Invalid("The generation cursor is managed by the server.");
            var original = JsonSerializer.SerializeToNode(record.Definition, JsonOptions)!.AsObject();
            foreach (var property in patch) original[property.Key] = property.Value?.DeepClone();
            var definition = ParseDefinition(original.ToJsonString());
            if (definition.Status is "cancelled" or "completed") throw Invalid("Use the series lifecycle action.");
            if (definition.SourceTaskId is not null || patch["template"] is JsonObject templatePatch &&
                (templatePatch.ContainsKey("catalogItemIds") || templatePatch.ContainsKey("deadlineReminderOffsetMinutes")))
                throw Invalid("Catalog links must come from the original source task.");
            definition = definition with
            {
                Template = definition.Template with
                {
                    ChecklistSteps = (patch["template"] as JsonObject)?.ContainsKey("checklistSteps") == true
                        ? definition.Template.ChecklistSteps : record.Definition.Template.ChecklistSteps,
                    CatalogItemIds = record.Definition.Template.CatalogItemIds,
                    DeadlineReminderOffsetMinutes = definition.MonthOnly ? null : record.Definition.Template.DeadlineReminderOffsetMinutes
                }
            };
            if (definition.Template.AuthorUserId != record.Definition.Template.AuthorUserId)
                throw Invalid("The series author cannot be changed.");
            var now = DateTimeOffset.UtcNow;
            // Updating a rule re-evaluates the generated horizon atomically; completed,
            // cancelled and individually modified tasks are never overwritten.
            var occurrences = tx.Occurrences;
            var edit = definition.Edit;
            var minimum = DateOnly.MinValue;
            if (edit != null)
            {
                var target = occurrences.SingleOrDefault(o => o.TaskId == edit.Id) ?? throw Missing();
                if (tx.GetTask(edit.Id)?.Metadata.Version != edit.Version || target.Skipped) throw Conflict();
                if (edit.Scope is not (RecurrenceChangeScope.ThisAndFuture or RecurrenceChangeScope.EntireSeries))
                    throw Invalid("Invalid scope.");
                if (edit.Scope == RecurrenceChangeScope.ThisAndFuture) minimum = target.LocalDate;
                definition = definition with { Edit = null };
                if (edit.Delete) definition = record.Definition with { Status = "cancelled" };
            }
            if (occurrences.Count > 500) throw Invalid("Rule update exceeds 500 generated tasks.");
            var through = occurrences.Count == 0 ? AddDaysClamped(definition.OccurrenceStartDate, 62)
                : occurrences.Max(o => o.LocalDate);
            if (record.Definition.NextGenerationDate is { } previousCursor && previousCursor.AddDays(-1) > through)
                through = previousCursor.AddDays(-1);
            var start = definition.OccurrenceStartDate;
            var dates = through < start ? new HashSet<DateOnly>() : GenerateDatesInWindows(definition, start, through);
            foreach (var occurrence in occurrences)
            {
                if (occurrence.LocalDate < minimum) continue;
                var task = tx.GetTask(occurrence.TaskId);
                if (occurrence.Skipped || task == null || task.Metadata.LifecycleState != EntityLifecycleState.Active) continue;
                if (edit?.Delete == true && (occurrence.TaskId == edit.Id || CanRegenerate(occurrence, task)))
                {
                    var active = task.WorkStatus is not (TaskWorkStatus.Completed or TaskWorkStatus.Cancelled);
                    tx.RequireEditable(occurrence.TaskId, cancel: active);
                    if (active)
                    {
                        var cancelled = task.Cancel(actor, now);
                        tx.SaveTask(cancelled, task.Metadata.Version);
                        task = cancelled;
                    }
                    tx.SaveTask(task.MoveToTrash(actor, now), task.Metadata.Version);
                    tx.SaveOccurrence(occurrence with { Skipped = true });
                    continue;
                }
                if (edit?.Delete == true || !CanRegenerate(occurrence, task)) continue;
                if (edit is not null) tx.RequireEditable(occurrence.TaskId, cancel: !dates.Contains(occurrence.LocalDate));
                if (!dates.Contains(occurrence.LocalDate))
                {
                    var updated = task!.Cancel(actor, now);
                    tx.SaveTask(updated, task.Metadata.Version);
                    tx.SaveOccurrence(occurrence with { Skipped = true });
                }
                else
                {
                    var preview = PreviewDate(definition, occurrence.LocalDate);
                    var schedule = Schedule(definition, preview);
                    var updated = task!.UpdateEditableFields(actor, now, definition.Template.Title,
                        RecurrenceTemplateData.ParsePriority(definition.Template.Priority),
                        new(true, schedule.StartsAtUtc), new(true, schedule.DeadlineUtc),
                        OccurrenceContent(definition, occurrence.LocalDate, task.Content), resolvedRecurrence: true);
                    var steps = definition.Template.ChecklistSteps ?? [];
                    if (!steps.SequenceEqual(occurrence.Template?.ChecklistSteps ?? []))
                    {
                        tx.ReplaceChecklist(task.Metadata.Id, steps);
                        if (updated.Metadata.Version == task.Metadata.Version) updated = task.Rename(actor, task.Title, now);
                    }
                    tx.SaveTask(updated, task.Metadata.Version);
                    tx.SaveOccurrence(occurrence with { GeneratedTaskVersion = updated.Metadata.Version, Template = definition.Template });
                }
            }
            record = record with
            {
                Version = checked(record.Version + 1),
                UpdatedAt = now,
                Definition = definition with { NextGenerationDate = start < minimum ? minimum : start }
            };
            record = MaterializeHorizon(record, actor, through < start ? AddDaysClamped(start, 62) : through, tx);
            tx.SaveSeries(record);
            return Reply(record);
        });

    public RecurrenceReply Generate(Guid org, Guid actor, Guid id, long version, string key, DateOnly throughDate) =>
        Execute(org, actor, id, "generate", key, $"{version}:{throughDate:yyyy-MM-dd}", (current, tx) =>
        {
            var record = RequireVersion(current, version);
            var updated = Materialize(record, actor, throughDate, tx, out var count);
            if (updated != record) { updated = updated with { Version = checked(record.Version + 1), UpdatedAt = DateTimeOffset.UtcNow }; tx.SaveSeries(updated); }
            return new(200, updated.Version, JsonSerializer.Serialize(new
            { seriesId = id, generatedCount = count, skippedCount = 0, throughDate, seriesVersion = updated.Version }, JsonOptions));
        });

    public RecurrenceReply SetStatus(Guid org, Guid actor, Guid id, long version, string key, string status) =>
        Execute(org, actor, id, status, key, version.ToString(), (current, tx) =>
        {
            var record = RequireVersion(current, version);
            var allowed = status switch
            {
                "paused" => record.Definition.Status == "active",
                "active" => record.Definition.Status == "paused",
                "cancelled" => record.Definition.Status is "active" or "paused",
                _ => false
            };
            if (!allowed) throw Invalid("Invalid recurrence status transition.");
            if (status == "cancelled")
                foreach (var occurrence in tx.Occurrences)
                {
                    var task = tx.GetTask(occurrence.TaskId);
                    if (!CanRegenerate(occurrence, task)) continue;
                    tx.SaveTask(task!.Cancel(actor, DateTimeOffset.UtcNow), task.Metadata.Version);
                }
            record = record with
            {
                Version = checked(record.Version + 1),
                UpdatedAt = DateTimeOffset.UtcNow,
                Definition = record.Definition with { Status = status }
            };
            tx.SaveSeries(record);
            return Reply(record);
        });

    public RecurrenceReply ApplyChange(Guid org, Guid actor, Guid id, long version, string key,
        DateOnly targetDate, int expectedTaskVersion, RecurrenceChangeScope scope, string title,
        string priority, int? duration, string? requestFingerprint = null) => Execute(org, actor, id, "apply-change", key,
            requestFingerprint ?? JsonSerializer.Serialize(new { version, targetDate, expectedTaskVersion, scope, title, priority, duration }, JsonOptions), (current, tx) =>
        {
            var record = RequireVersion(current, version);
            if (!Enum.IsDefined(scope)) throw Invalid("Choose a change scope.");
            if (record.Definition.MonthOnly && duration is not null) throw Invalid("Month-only occurrences have no planned duration.");
            if (record.Definition.Status is "cancelled" or "completed") throw Invalid("A terminal series cannot be edited.");
            var target = tx.Occurrences.SingleOrDefault(o => o.LocalDate == targetDate) ?? throw Missing();
            var targetTask = tx.GetTask(target.TaskId) ?? throw Missing();
            if (targetTask.Metadata.Version != expectedTaskVersion) throw Conflict();
            var template = record.Definition.Template with
            {
                Title = title,
                Priority = priority,
                PlannedDurationMinutes = duration,
                TemplateVersion = record.Definition.Template.TemplateVersion + 1
            };
            _ = template.ToDomain();
            var selected = tx.Occurrences.Where(o => scope == RecurrenceChangeScope.EntireSeries
                || (scope == RecurrenceChangeScope.ThisOccurrence ? o.LocalDate == targetDate : o.LocalDate >= targetDate)).ToArray();
            if (selected.Length > 500) throw Invalid("Change window exceeds 500 tasks.");
            var changed = new List<Guid>();
            foreach (var occurrence in selected)
            {
                var task = tx.GetTask(occurrence.TaskId);
                if (task is null || occurrence.Skipped || task.Metadata.LifecycleState != EntityLifecycleState.Active
                    || task.WorkStatus is TaskWorkStatus.Completed or TaskWorkStatus.Cancelled) continue;
                if (scope != RecurrenceChangeScope.ThisOccurrence && !CanRegenerate(occurrence, task)) continue;
                var end = record.Definition.Plan == null && duration.HasValue && task.Schedule.StartsAtUtc.HasValue
                    ? task.Schedule.StartsAtUtc.Value.AddMinutes(duration.Value) : task.Schedule.DeadlineUtc;
                var updated = task.UpdateEditableFields(actor, DateTimeOffset.UtcNow, title, RecurrenceTemplateData.ParsePriority(priority),
                    new(true, task.Schedule.StartsAtUtc), new(true, end),
                    record.Definition.Plan == null ? null : task.Content with { PlannedDurationMinutes = duration });
                tx.SaveTask(updated, task.Metadata.Version); changed.Add(task.Metadata.Id);
                tx.SaveOccurrence(occurrence with
                {
                    GeneratedTaskVersion = updated.Metadata.Version,
                    Template = scope == RecurrenceChangeScope.ThisOccurrence
                        ? (occurrence.Template ?? record.Definition.Template) with { Title = title, Priority = priority, PlannedDurationMinutes = duration }
                        : template,
                    IsException = occurrence.IsException || scope == RecurrenceChangeScope.ThisOccurrence,
                });
            }
            // Future template changes start at the selected occurrence. Already generated
            // earlier tasks are untouched. New dates always lie after the generation cursor.
            record = record with
            {
                Version = checked(record.Version + 1),
                UpdatedAt = DateTimeOffset.UtcNow,
                Definition = scope == RecurrenceChangeScope.ThisOccurrence ? record.Definition : record.Definition with { Template = template }
            };
            tx.SaveSeries(record);
            return new(200, record.Version, JsonSerializer.Serialize(new
            {
                series = ToResponse(record),
                changedTaskIds = changed,
                regeneratedOccurrenceCount = 0
            }, JsonOptions));
        });

    public static IReadOnlyList<RecurrencePreviewItem> Preview(RecurrenceDefinition definition, DateOnly from, int limit)
    {
        definition.Validate();
        if (limit is < 1 or > 500) throw Invalid("Preview limit must be 1–500.");
        var rule = definition.ToRule();
        var first = from > rule.OccurrenceStartDate ? from : rule.OccurrenceStartDate;
        var result = new List<RecurrencePreviewItem>();
        // Bounded windows also allow sparse yearly rules without materializing years of tasks.
        var maximum = AddDaysClamped(rule.OccurrenceStartDate, RecurrenceGenerator.MaxScanDays);
        for (var start = first; start <= maximum && result.Count < limit;)
        {
            var end = AddDaysClamped(start, 365);
            if (end > maximum) end = maximum;
            if (rule.UntilDate.HasValue && start > rule.UntilDate) break;
            var dates = RecurrenceGenerator.GenerateDates(rule, start, end);
            result.AddRange(dates.Take(limit - result.Count).Select(d => PreviewDate(definition, d)));
            if (end == DateOnly.MaxValue || end == maximum) break;
            start = end.AddDays(1);
        }
        return result;
    }

    public static RecurrencePreviewItem PreviewDate(RecurrenceDefinition definition, DateOnly date)
    {
        if (definition.Plan is { } plan)
        {
            var start = plan.Start(date);
            var instant = definition.LocalStartTime is { } time ? ResolveLocal(start, time, definition.TimeZone) : null;
            var deadline = plan.DeadlineTime is { } due && plan.Due(date) is { } day
                ? ResolveLocal(day, due, plan.DeadlineZone ?? definition.TimeZone) : null;
            return new(date.ToString("yyyy-MM-dd"), date, instant, deadline, "none");
        }
        if (definition.MonthOnly || definition.LocalStartTime is null) return new(date.ToString("yyyy-MM-dd"), date, null, null, "none");
        var zone = TimeZoneInfo.FindSystemTimeZoneById(definition.TimeZone);
        var local = date.ToDateTime(definition.LocalStartTime.Value, DateTimeKind.Unspecified);
        var adjustment = "none";
        // Deterministic wall-clock policy: advance gaps to the first valid minute;
        // choose the earlier instant at an overlap.
        for (var i = 0; zone.IsInvalidTime(local) && i < 1440; i++) { local = local.AddMinutes(1); adjustment = "shifted_forward"; }
        if (zone.IsInvalidTime(local)) throw Invalid("The occurrence falls in an unsupported time-zone gap.");
        DateTime utc;
        if (zone.IsAmbiguousTime(local))
        { utc = new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime; adjustment = "earlier_offset"; }
        else utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
        var minutes = definition.Template.DeadlineOffsetMinutes ?? definition.Template.PlannedDurationMinutes;
        return new(date.ToString("yyyy-MM-dd"), date, utc, minutes.HasValue ? utc.AddMinutes(minutes.Value) : null, adjustment);
    }

    /// <summary>
    /// Materializes a rule patch horizon that may span more than one 366-day generation
    /// window, advancing through the stored <c>NextGenerationDate</c> cursor. Windows are
    /// processed one at a time so long-lived sparse series stay editable.
    /// </summary>
    private static RecurrenceRecord MaterializeHorizon(RecurrenceRecord record, Guid actor, DateOnly target,
        IRecurrenceTransaction tx)
    {
        var cursor = record.Definition.NextGenerationDate ?? record.Definition.OccurrenceStartDate;
        while (cursor <= target)
        {
            var windowEnd = target.DayNumber - cursor.DayNumber > 366 ? AddDaysClamped(cursor, 366) : target;
            record = Materialize(record, actor, windowEnd, tx, out _);
            var next = record.Definition.NextGenerationDate;
            if (next is not { } nextDate || nextDate <= cursor || nextDate > target)
            {
                break;
            }

            cursor = nextDate;
        }

        return record;
    }

    /// <summary>
    /// Computes the occurrence dates a patched rule keeps across the whole generated span,
    /// splitting the span into 366-day windows to respect the generator's per-window limits.
    /// </summary>
    private static HashSet<DateOnly> GenerateDatesInWindows(RecurrenceDefinition definition, DateOnly start, DateOnly through)
    {
        var dates = new HashSet<DateOnly>();
        for (var cursor = start; cursor <= through;)
        {
            var windowEnd = through.DayNumber - cursor.DayNumber > 366 ? AddDaysClamped(cursor, 366) : through;
            foreach (var date in RecurrenceGenerator.GenerateDates(definition.ToRule(), cursor, windowEnd))
            {
                dates.Add(date);
            }

            if (windowEnd >= through || windowEnd == DateOnly.MaxValue)
            {
                break;
            }

            cursor = windowEnd.AddDays(1);
        }

        return dates;
    }

    private static RecurrenceRecord Materialize(RecurrenceRecord record, Guid actor, DateOnly through,
        IRecurrenceTransaction tx, out int count)
    {
        count = 0;
        if (record.Definition.Status != "active") return record;
        var definition = record.Definition;
        var start = definition.NextGenerationDate ?? definition.OccurrenceStartDate;
        if (through < definition.OccurrenceStartDate || through == DateOnly.MaxValue) throw Invalid("Invalid generation horizon.");
        if (through < start) return record;
        if (through.DayNumber - start.DayNumber > 366) throw Invalid("Extend the generation horizon in windows of at most 366 days.");
        var dates = RecurrenceGenerator.GenerateDates(definition.ToRule(), start, through);
        var existing = tx.Occurrences.Select(o => o.LocalDate).ToHashSet();
        foreach (var date in dates.Where(d => !existing.Contains(d)))
        {
            var preview = PreviewDate(definition, date);
            var task = TaskAggregate.Create(Guid.NewGuid(), record.OrganizationId, definition.Template.AuthorUserId, definition.Template.Title,
                DateTimeOffset.UtcNow, RecurrenceTemplateData.ParsePriority(definition.Template.Priority), Schedule(definition, preview),
                OccurrenceContent(definition, date), resolvedRecurrence: true);
            tx.SaveTask(task, null);
            if (definition.Template.ChecklistSteps is { Length: > 0 } steps) tx.ReplaceChecklist(task.Metadata.Id, steps);
            if (definition.Template.CatalogItemIds is { Length: > 0 } targets) tx.AddCatalogLinks(task.Metadata.Id, targets);
            tx.SaveOccurrence(new(date, task.Metadata.Id, GeneratedTaskVersion: task.Metadata.Version, Template: definition.Template));
            count++;
        }
        // Keep the series editable after the last scheduled occurrence. Completion is a
        // separate lifecycle state; reaching a generation horizon is not task completion.
        return record with { Definition = definition with { NextGenerationDate = through.AddDays(1) } };
    }

    public static DateTime? ResolveLocal(DateOnly date, TimeOnly time, string zoneId)
    {
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone)) throw new ArgumentException("Неизвестный часовой пояс.");
        var local = date.ToDateTime(time);
        for (var i = 0; zone.IsInvalidTime(local) && i < 1440; i++) local = local.AddMinutes(1);
        return zone.IsAmbiguousTime(local)
            ? new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime
            : TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    private static TaskCardContent OccurrenceContent(RecurrenceDefinition definition, DateOnly date, TaskCardContent? previous = null)
    {
        var template = definition.Template;
        var card = previous ?? new();
        if (definition.Plan is { } plan)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(definition.TimeZone);
            var local = PreviewDate(definition, date).StartAtUtc is { } at ? TimeZoneInfo.ConvertTimeFromUtc(at, zone) : (DateTime?)null;
            card = card with
            {
                ScheduledDate = plan.Start(date),
                ScheduledEndDate = plan.End(date),
                StartTimeLocal = local.HasValue ? TimeOnly.FromDateTime(local.Value) : null,
                ScheduleTimeZone = local.HasValue ? definition.TimeZone : null,
                PlannedDurationMinutes = template.PlannedDurationMinutes,
                DeadlineDate = plan.DeadlineTime == null ? plan.Due(date) : null,
                DeadlineTimeZone = plan.DeadlineZone
            };
        }
        return card with
        {
            ProjectId = previous is null ? template.ProjectId : previous.ProjectId,
            RequesterUserId = previous is null ? template.RequesterUserId : previous.RequesterUserId,
            PrimaryCounterpartyObjectId = previous is null ? template.PrimaryCounterpartyObjectId : previous.PrimaryCounterpartyObjectId,
            AssigneeIds = previous?.AssigneeIds ?? template.AssigneeIds,
            WatcherIds = previous?.WatcherIds ?? template.WatcherIds,
            Description = template.Description,
            PlanningMonth = definition.Plan is { } period ? period.PlanningMonth : definition.PlanningMonthFor(date),
            DeadlineReminderOffsetMinutes = definition.MonthOnly ? null : previous == null ? template.DeadlineReminderOffsetMinutes : previous.DeadlineReminderOffsetMinutes
        };
    }

    private static TaskSchedule Schedule(RecurrenceDefinition definition, RecurrencePreviewItem preview)
    {
        if (definition.Plan != null) return TaskSchedule.Create(preview.StartAtUtc, preview.DeadlineAt);
        if (definition.MonthOnly) return TaskSchedule.Create(null, null);
        if (preview.StartAtUtc.HasValue)
            return TaskSchedule.Create(new DateTimeOffset(preview.StartAtUtc.Value), preview.DeadlineAt.HasValue ? new DateTimeOffset(preview.DeadlineAt.Value) : null);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(definition.TimeZone);
        var start = TimeZoneInfo.ConvertTimeToUtc(preview.LocalDate.ToDateTime(TimeOnly.MinValue), zone);
        var end = TimeZoneInfo.ConvertTimeToUtc(preview.LocalDate.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
        return TaskSchedule.Create(new DateTimeOffset(start), new DateTimeOffset(end));
    }
    private RecurrenceReply Execute(Guid org, Guid actor, Guid id, string operation, string key, string body,
        Func<RecurrenceRecord?, IRecurrenceTransaction, RecurrenceReply> action)
    {
        if (org == Guid.Empty || actor == Guid.Empty || key.Length is < 8 or > 200 || key.Any(c => c < '!' || c > '~'))
            throw Invalid("An authenticated organization and an 8–200 character idempotency key are required.");
        return store.Execute(org, actor, id, operation, key,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))), action);
    }
    private static bool CanRegenerate(RecurrenceOccurrenceRecord occurrence, TaskAggregate? task) => task is not null
        && !occurrence.IsException && task.Metadata.Version == occurrence.GeneratedTaskVersion
        && task.Metadata.LifecycleState == EntityLifecycleState.Active && task.WorkStatus == TaskWorkStatus.New;
    private static RecurrenceDefinition ParseDefinition(string json)
    { var definition = JsonSerializer.Deserialize<RecurrenceDefinition>(json, JsonOptions) ?? throw Invalid("Missing recurrence definition."); definition.Validate(); return definition; }
    private static RecurrenceRecord RequireVersion(RecurrenceRecord? record, long version)
    { if (record is null) throw Missing(); if (record.Version != version) throw Conflict(); return record; }
    private static RecurrenceReply Reply(RecurrenceRecord record, int status = 200) => new(status, record.Version, JsonSerializer.Serialize(ToResponse(record), JsonOptions));
    private static DateOnly AddDaysClamped(DateOnly date, int days) => DateOnly.FromDayNumber(Math.Min(DateOnly.MaxValue.DayNumber, date.DayNumber + days));
    private static RecurrenceRequestException Invalid(string message) => new(422, "VALIDATION_FAILED", message);
    private static RecurrenceRequestException Missing() => new(404, "OBJECT_NOT_VISIBLE", "The recurrence or occurrence is absent or not visible.");
    private static RecurrenceRequestException Conflict() => new(412, "VERSION_CONFLICT", "The series or task has changed. Reload before editing.");
}
