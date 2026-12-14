using Task.Application.Calendar;
using Task.Desktop.Calendar;
using Task.Desktop.TaskApi;
using Task.Domain.Recurrence;
using Result = Task.Desktop.TaskApi.DesktopTaskWriteResult<Task.Desktop.TaskApi.DesktopTaskDto>;

namespace Task.Desktop.ViewModels;

public sealed partial class RecurrencePaneViewModel
{
    private async System.Threading.Tasks.Task<DesktopRecurrenceSeries?> FindSeries(Guid id, CancellationToken token)
    {
        var reply = await _client.ExecuteAsync(new DesktopRecurrenceCommand.List(), token);
        return (reply as DesktopCalendarResult<DesktopRecurrenceReply>.Succeeded)?.Value.Items?.FirstOrDefault(s => s.Id == id);
    }

    internal async System.Threading.Tasks.Task LoadInlineAsync(TaskEditorViewModel editor)
    {
        if (editor.SourceTask?.RecurrenceSeriesId is not { } id) return;
        try
        {
            editor.Series = await FindSeries(id, _lifetime.Token);
            if (editor.Series != null && !editor.Repeat.Modified) editor.Repeat.Load(RepeatPattern.From(editor.Series.Definition));
            else if (editor.Series == null) editor.SetStatus("Правило серии недоступно. Можно изменить отдельную задачу.");
        }
        catch (OperationCanceledException) { }
    }

    private static Result Failure(string message) => new Result.ValidationFailure(message, new Dictionary<string, IReadOnlyList<string>>());

    internal static RecurrenceDefinition Definition(DesktopTaskDto row, Guid actor, RepeatPattern rule,
        DesktopRecurrenceSeries? series = null, OccurrenceEdit? edit = null, int shift = 0)
    {
        var card = row.Card!;
        var start = card.ScheduledDate ?? throw new ArgumentException("Для серии выберите дату.");
        var zone = card.ScheduleTimeZone ?? series?.Definition.TimeZone ?? TimeZoneInfo.Local.Id;
        var deadlineZone = card.DeadlineTimeZone ?? zone;
        var instant = row.DeadlineAtUtc is { } utc ? TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.FindSystemTimeZoneById(deadlineZone)).DateTime : (DateTime?)null;
        var deadline = instant.HasValue ? DateOnly.FromDateTime(instant.Value) : card.DeadlineDate;
        var template = (series?.Definition.Template ?? new RecurrenceTemplateData { AuthorUserId = actor, Title = row.Title }) with
        {
            Title = row.Title,
            Description = card.Description,
            ProjectId = card.ProjectId,
            Priority = row.Priority.ToString().ToLowerInvariant(),
            PlannedDurationMinutes = card.PlannedDurationMinutes,
            AssigneeIds = card.AssigneeIds.ToArray(),
            WatcherIds = card.WatcherIds.ToArray(),
            RequesterUserId = card.RequesterUserId,
            PrimaryCounterpartyObjectId = row.OrganizationId == Guid.Empty ? null : card.PrimaryCounterpartyObjectId
        };
        return rule.Apply(new RecurrenceDefinition
        {
            Frequency = rule.Frequency,
            Interval = rule.Interval,
            OccurrenceStartDate = rule.Start,
            Template = template,
            TimeZone = zone,
            LocalStartTime = card.StartTimeLocal,
            SourceTaskId = series == null ? row.Id : null,
            SourceTaskVersion = series == null ? row.Version : null,
            Edit = edit,
            Plan = new((card.ScheduledEndDate ?? start).DayNumber - start.DayNumber, deadline?.DayNumber - start.DayNumber,
                instant.HasValue ? TimeOnly.FromDateTime(instant.Value) : null, deadline.HasValue ? deadlineZone : null,
                card.PlanningMonth, shift)
        });
    }

    internal async System.Threading.Tasks.Task<Result> SaveInlineAsync(TaskEditorViewModel? editor, DesktopTaskDto? source,
        DesktopCreateTaskCommand? create, DesktopPatchTaskCommand? patch, CancellationToken token)
    {
        var rule = editor?.Repeat.Build();
        if (rule != null && !rule.Preview().Any()) return Failure("Нет дат для этого правила.");
        var series = editor?.Series;
        var key = create?.IdempotencyKey ?? patch!.IdempotencyKey;
        if (source?.RecurrenceSeriesId is { } id)
        {
            var scope = Views.SeriesScope.Ask("Изменить задачу");
            if (!scope.HasValue) return Failure("Изменение отменено.");
            if (scope == RecurrenceChangeScope.ThisOccurrence) return await _tasks!.PatchTaskAsync(patch!, token);
            series ??= await FindSeries(id, token);
            if (series == null || series.Definition.MonthOnly) return Failure("Откройте правило в разделе повторений календаря.");
            var input = patch!;
            var row = source with
            {
                Title = input.Title.IsSpecified ? input.Title.Value! : source.Title,
                Priority = input.Priority.IsSpecified ? input.Priority.Value : source.Priority,
                StartAtUtc = input.StartAtUtc.IsSpecified ? input.StartAtUtc.Value : source.StartAtUtc,
                DeadlineAtUtc = input.DeadlineAtUtc.IsSpecified ? input.DeadlineAtUtc.Value : source.DeadlineAtUtc,
                Card = (source.Card ?? new()).Apply(input.CardPatch)
            };
            if (row.Card.ScheduledDate == null || source.Card?.ScheduledDate == null)
                return Failure("Для переноса серии выберите дату начала.");
            var shift = (series.Definition.Plan?.Shift ?? 0) + row.Card.ScheduledDate.Value.DayNumber - source.Card.ScheduledDate.Value.DayNumber;
            if (editor?.Repeat.Modified != true) rule = RepeatPattern.From(series.Definition);
            else if (rule == null) rule = RepeatPattern.From(series.Definition) with { Until = source.Card.ScheduledDate, Count = null };
            else if (scope == RecurrenceChangeScope.EntireSeries) rule = rule with { Start = series.Definition.OccurrenceStartDate };
            var updated = Definition(row, _actor, rule, series, new(source.Id, source.Version, scope.Value), shift);
            var reply = await _client.ExecuteAsync(new DesktopRecurrenceCommand.Save(id, series.Version, updated, key), token);
            if (reply is DesktopCalendarResult<DesktopRecurrenceReply>.VersionConflict) return new Result.VersionConflict();
            if (reply is not DesktopCalendarResult<DesktopRecurrenceReply>.Succeeded)
                return Failure("Серия не сохранена. Проверьте права, даты и версию задачи.");
            Changed?.Invoke();
            return await _tasks!.GetTaskByIdAsync(source.Id, token) is DesktopTasksApiResult<DesktopTaskDto>.Succeeded saved
                ? new Result.Succeeded(saved.Value, saved.Value.Version, false) : new Result.NotFound();
        }
        var result = create != null ? await _tasks!.CreateTaskAsync(create, token) : await _tasks!.PatchTaskAsync(patch!, token);
        if (rule == null || result is not Result.Succeeded success) return result;
        var definition = Definition(success.Value, _actor, rule);
        var attached = await _client.ExecuteAsync(new DesktopRecurrenceCommand.Save(null, null, definition, "inline-" + key), token);
        if (attached is not DesktopCalendarResult<DesktopRecurrenceReply>.Succeeded { Value.Series: { } created })
        {
            editor!.SavedWithoutSeries = true;
            return result;
        }
        Changed?.Invoke();
        if (rule.Preview().First() != rule.Start &&
            await _tasks!.GetTaskByIdAsync(success.Value.Id, token) is DesktopTasksApiResult<DesktopTaskDto>.Succeeded moved)
            return new Result.Succeeded(moved.Value, moved.Value.Version, false);
        return success with { Value = success.Value with { RecurrenceSeriesId = created.Id } };
    }

    // null cancels, false uses the normal one-task endpoint, true means the series transaction moved the selection.
    internal async System.Threading.Tasks.Task<bool?> TrashSeriesAsync(DesktopTaskDto row, CancellationToken token)
    {
        if (row.RecurrenceSeriesId is not { } id) return false;
        var scope = Views.SeriesScope.Ask("Переместить в корзину");
        if (scope == null) return null;
        if (scope == RecurrenceChangeScope.ThisOccurrence) return false;
        var series = await FindSeries(id, token);
        if (series == null) return null;
        var request = series.Definition with { Edit = new(row.Id, row.Version, scope.Value, true) };
        var reply = await _client.ExecuteAsync(new DesktopRecurrenceCommand.Save(id, series.Version, request, Guid.NewGuid().ToString("D")), token);
        if (reply is not DesktopCalendarResult<DesktopRecurrenceReply>.Succeeded) return null;
        Changed?.Invoke();
        return true;
    }
}
