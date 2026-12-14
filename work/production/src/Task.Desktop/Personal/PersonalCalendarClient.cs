using System.Text.Json;
using Task.Application.Calendar;
using Microsoft.Data.Sqlite;
using Task.Desktop.Calendar;
using Task.Desktop.TaskApi;
using Task.Domain.Calendar;

namespace Task.Desktop.Personal;

public sealed partial class PersonalTaskStore
{
    private static readonly JsonSerializerOptions PlanningJson = new(JsonSerializerDefaults.Web);
    private DesktopCalendarEvent? Event(Guid id, SqliteTransaction? tx)
    {
        using var c = Command("SELECT payload FROM personal_events WHERE id=$id AND lifecycle='active';", tx, ("$id", id.ToString("D")));
        return c.ExecuteScalar() is string json ? JsonSerializer.Deserialize<DesktopCalendarEvent>(json, PlanningJson) : null;
    }
    public DesktopCalendarEvent? GetEvent(Guid id) => Locked(() =>
    {
        var item = Event(id, null);
        return item?.Repeat?.SeriesId is { } series && ReadEventSeries(series, null) is { } state
            ? item with { Repeat = state.Info } : item;
    });
    public IReadOnlyList<DesktopCalendarEvent> Events() => Locked(() =>
    {
        using var c = Command("SELECT payload FROM personal_events WHERE lifecycle='active' ORDER BY id;"); using var r = c.ExecuteReader();
        var events = new List<DesktopCalendarEvent>();
        while (r.Read()) events.Add(JsonSerializer.Deserialize<DesktopCalendarEvent>(r.GetString(0), PlanningJson)!);
        return (IReadOnlyList<DesktopCalendarEvent>)events;
    });
    public DesktopCalendarEvent SaveEvent(Guid? id, long? version, DesktopCalendarEventCommand draft) => Locked(() =>
    {
        var timing = CalendarEventTiming.Create(draft.EventDate, draft.IsAllDay, draft.StartAtUtc, draft.EndAtUtc, draft.TimeZoneId);
        if (string.IsNullOrWhiteSpace(draft.Title) || draft.Title.Trim().Length > 500 || draft.Description?.Length > 10000
            || draft.Status is not ("scheduled" or "cancelled") || draft.Attendees?.Count > 0)
            throw new ArgumentException("Проверьте событие. Участники компании недоступны в Personal.");
        using var tx = _database.Connection.BeginTransaction(); ValidateProjectLink(draft.ProjectId, tx);
        var old = id is { } eventId ? Event(eventId, tx) ?? throw new PersonalTaskNotFoundException() : null;
        if (old is not null && old.Version != version) throw new PersonalVersionConflictException();
        if (draft.Repeat != null || old?.Repeat != null)
        {
            var seed = new EventSeed(draft.ProjectId, draft.Title.Trim(), draft.Description, draft.EventDate, draft.StartAtUtc, draft.EndAtUtc,
                draft.TimeZoneId, draft.Status == "scheduled" ? CalendarEventStatus.Scheduled : CalendarEventStatus.Cancelled, [], []);
            var target = id ?? draft.Repeat?.RequestId ?? Guid.NewGuid();
            if (id == null && Event(target, tx) is { } replay)
            {
                if (replay.Repeat?.SeriesId is { } replayId && ReadEventSeries(replayId, tx) is { } previous
                    && previous.FirstId == target && JsonSerializer.Serialize(previous.Seed, PlanningJson) == JsonSerializer.Serialize(seed, PlanningJson)
                    && JsonSerializer.Serialize(previous.Pattern, PlanningJson) == JsonSerializer.Serialize(draft.Repeat?.Pattern, PlanningJson))
                    return replay;
                throw new PersonalVersionConflictException();
            }
            var state = old?.Repeat?.SeriesId is { } series ? ReadEventSeries(series, tx) ?? throw new PersonalVersionConflictException()
                : new EventSeries { Pattern = draft.Repeat?.Pattern ?? throw new ArgumentException(), Seed = seed };
            var changes = state.Change(target, (int)(version ?? 0), draft.Repeat ?? state.Info, seed);
            PersistSeries(state, changes, tx);
            var result = Event(target, tx)!;
            tx.Commit();
            return result;
        }
        var now = _clock.GetUtcNow(); var next = (old?.Version ?? 0) + 1;
        var saved = new DesktopCalendarEvent(old?.Id ?? Guid.NewGuid(), Guid.Empty, next, old?.CreatedAtUtc ?? now, now,
            draft.ProjectId, draft.Title.Trim(), draft.Description, timing.EventDate, timing.IsAllDay, timing.StartAtUtc,
            timing.EndAtUtc, timing.TimeZoneId, draft.Status, [], $"\"v{next}\"");
        using var c = Command("""
            INSERT INTO personal_events (id,version,payload,project_id,lifecycle) VALUES ($id,$version,$payload,$project,'active')
            ON CONFLICT(id) DO UPDATE SET version=$version,payload=$payload,project_id=$project,lifecycle='active';
            """, tx, ("$id", saved.Id.ToString("D")), ("$version", saved.Version),
            ("$payload", JsonSerializer.Serialize(saved, PlanningJson)), ("$project", saved.ProjectId?.ToString("D")));
        c.ExecuteNonQuery(); tx.Commit(); return saved;
    });
    public DesktopCalendarTrashReceipt TrashEvent(Guid id, long version, EventRepeat? repeat = null) => Locked<DesktopCalendarTrashReceipt>(() =>
    {
        using var tx = _database.Connection.BeginTransaction(); var current = Event(id, tx) ?? throw new PersonalTaskNotFoundException();
        if (current.Version != version) throw new PersonalVersionConflictException();
        if (current.Repeat?.SeriesId is { } series)
        {
            var state = ReadEventSeries(series, tx) ?? throw new PersonalVersionConflictException();
            PersistSeries(state, state.Change(id, (int)version, repeat ?? state.Info, null), tx);
            tx.Commit();
            return new(id, version + 1);
        }
        var next = current.Version + 1;
        using var c = Command("UPDATE personal_events SET version=$next,lifecycle='trashed' WHERE id=$id AND version=$version;", tx, ("$next", next), ("$id", id.ToString("D")), ("$version", version));
        if (c.ExecuteNonQuery() != 1) throw new PersonalVersionConflictException(); tx.Commit(); return new(id, next);
    });
    public DesktopCalendarEvent RestoreEvent(Guid id, long version) => Locked(() =>
    {
        using var tx = _database.Connection.BeginTransaction();
        DesktopCalendarEvent current;
        {
            using var read = Command("SELECT payload,version FROM personal_events WHERE id=$id AND lifecycle='trashed';", tx, ("$id", id.ToString("D")));
            using var row = read.ExecuteReader(); if (!row.Read()) throw new PersonalTaskNotFoundException();
            if (row.GetInt64(1) != version) throw new PersonalVersionConflictException();
            current = JsonSerializer.Deserialize<DesktopCalendarEvent>(row.GetString(0), PlanningJson)!;
        }
        var next = current with { Version = version + 1, UpdatedAtUtc = _clock.GetUtcNow(), EntityTag = $"\"v{version + 1}\"" };
        using var update = Command("UPDATE personal_events SET version=$version,payload=$payload,lifecycle='active' WHERE id=$id AND version=$expected;", tx, ("$version", next.Version), ("$payload", JsonSerializer.Serialize(next, PlanningJson)), ("$id", id.ToString("D")), ("$expected", version));
        if (update.ExecuteNonQuery() != 1) throw new PersonalVersionConflictException(); tx.Commit(); return next;
    });
    public IReadOnlyList<DesktopScheduleItem> Schedule(DateTimeOffset from, DateTimeOffset to, string zoneId) => Locked(() =>
    {
        if (to <= from || (to - from).TotalDays > 370) throw new ArgumentException("Invalid calendar range.");
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(to.AddTicks(-1), zone).DateTime);
        var items = new List<DesktopScheduleItem>();
        foreach (var task in List())
        {
            var card = task.Card;
            var start = task.StartAtUtc;
            var date = card?.ScheduledEndDate is not null ? card.ScheduledDate : start is { } instant ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime) : card?.ScheduledDate;
            // A deadline is not a task start. Date-only tasks keep their calendar date.
            if (date is null) continue;
            var end = start is { } s && card?.PlannedDurationMinutes is { } minutes ? s.AddMinutes(minutes) : (DateTimeOffset?)null;
            if (card?.ScheduledEndDate is not null ? !card.Intersects(first, last) : start is { } at ? at >= to || (end ?? at) < from : date < first || date > last) continue;
            using var relation = Command("SELECT series_id FROM personal_occurrences WHERE task_id=$task;", null, ("$task", task.Id.ToString("D")));
            var series = relation.ExecuteScalar() is string v ? Guid.Parse(v) : (Guid?)null;
            items.Add(new(task.Id, DesktopScheduleItemType.Task, task.Title, date.Value, start, end, start is null,
                card?.ProjectId, TaskStatusCode(task.Status), (DesktopCalendarPriority)task.Priority, series, card?.Description, card?.ScheduledEndDate));
        }
        foreach (var e in Events())
        {
            if (e.IsAllDay ? e.EventDate < first || e.EventDate > last : e.StartAtUtc >= to || e.EndAtUtc <= from) continue;
            items.Add(new(e.Id, DesktopScheduleItemType.CalendarEvent, e.Title, e.EventDate, e.StartAtUtc, e.EndAtUtc,
                e.IsAllDay, e.ProjectId, e.Status, null, Description: e.Description));
        }
        return (IReadOnlyList<DesktopScheduleItem>)items.OrderBy(i => i.LocalDate).ThenBy(i => i.StartAtUtc).ThenBy(i => i.ObjectId).ToArray();
    });
    internal static string TaskStatusCode(DesktopTaskStatus status) => status switch
    { DesktopTaskStatus.New => "new", DesktopTaskStatus.InProgress => "in_progress", DesktopTaskStatus.Review => "review", DesktopTaskStatus.Completed => "completed", _ => "cancelled" };
    public IReadOnlyList<DesktopScheduleConflict> Conflicts(DateTimeOffset from, DateTimeOffset to)
    {
        var timed = Schedule(from, to, "UTC").Where(i => !i.IsAllDay && i.StartAtUtc.HasValue && i.Status is not ("completed" or "cancelled")).ToArray();
        var conflicts = new List<DesktopScheduleConflict>();
        for (var i = 0; i < timed.Length; i++)
            for (var j = i + 1; j < timed.Length; j++)
            {
                var left = timed[i]; var right = timed[j];
                var overlap = CalendarOverlapPolicy.Evaluate(CalendarTimelinePlacement.Timeline(left.StartAtUtc!.Value, left.EndAtUtc),
                    CalendarTimelinePlacement.Timeline(right.StartAtUtc!.Value, right.EndAtUtc));
                if (overlap.HasOverlap) conflicts.Add(new(left.ObjectId, right.ObjectId, overlap.OverlapStartUtc!.Value,
                    overlap.OverlapEndUtc ?? to, DesktopConflictSeverity.Warning));
            }
        return conflicts;
    }
}

public sealed class PersonalCalendarClient(PersonalTaskStore store) : IDesktopCalendarApiClient
{
    internal static System.Threading.Tasks.Task<DesktopCalendarResult<T>> Execute<T>(Func<T> action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); DesktopCalendarResult<T> result;
        try { result = new DesktopCalendarResult<T>.Succeeded(action()); }
        catch (PersonalVersionConflictException) { result = new DesktopCalendarResult<T>.VersionConflict(); }
        catch (PersonalTaskNotFoundException) { result = new DesktopCalendarResult<T>.NotFound(); }
        catch (Exception e) when (e is ArgumentException or FormatException or TimeZoneNotFoundException or InvalidTimeZoneException)
        { result = new DesktopCalendarResult<T>.ValidationFailure(e.Message); }
        catch (Exception e) when (e is SqliteException or System.IO.IOException or UnauthorizedAccessException)
        { result = new DesktopCalendarResult<T>.ValidationFailure("Данные не сохранены. Черновик остался в форме; проверьте свободное место и доступ к Personal DB."); }
        return System.Threading.Tasks.Task.FromResult(result);
    }
    public System.Threading.Tasks.Task<DesktopCalendarResult<DesktopSchedulePage>> GetScheduleAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, string timeZoneId, CancellationToken cancellationToken) =>
        Execute(() => new DesktopSchedulePage(store.Schedule(fromUtc, toUtc, timeZoneId), fromUtc, toUtc), cancellationToken);
    public System.Threading.Tasks.Task<DesktopCalendarResult<DesktopCalendarEvent>> GetEventAsync(Guid eventId, CancellationToken cancellationToken) =>
        Execute(() => store.GetEvent(eventId) ?? throw new PersonalTaskNotFoundException(), cancellationToken);
    public System.Threading.Tasks.Task<DesktopCalendarResult<IReadOnlyList<DesktopScheduleConflict>>> GetConflictsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) =>
        Execute(() => store.Conflicts(fromUtc, toUtc), cancellationToken);
    public System.Threading.Tasks.Task<DesktopCalendarResult<DesktopCalendarEvent>> CreateEventAsync(DesktopCalendarEventCommand command, CancellationToken cancellationToken) =>
        Execute(() => store.SaveEvent(null, null, command), cancellationToken);
    public System.Threading.Tasks.Task<DesktopCalendarResult<DesktopCalendarEvent>> UpdateEventAsync(Guid eventId, long expectedVersion, DesktopCalendarEventCommand command, CancellationToken cancellationToken) =>
        Execute(() => store.SaveEvent(eventId, expectedVersion, command), cancellationToken);
    public System.Threading.Tasks.Task<DesktopCalendarResult<DesktopCalendarTrashReceipt>> TrashSeriesAsync(Guid id, long version, EventRepeat repeat, CancellationToken token) =>
        Execute(() => store.TrashEvent(id, version, repeat), token);
    public System.Threading.Tasks.Task<DesktopCalendarResult<DesktopCalendarTrashReceipt>> TrashEventAsync(Guid eventId, long expectedVersion, CancellationToken cancellationToken) => Execute(() => store.TrashEvent(eventId, expectedVersion), cancellationToken);
    public System.Threading.Tasks.Task<DesktopCalendarResult<DesktopCalendarEvent>> RestoreTrashedEventAsync(Guid eventId, long expectedVersion, CancellationToken cancellationToken) => Execute(() => store.RestoreEvent(eventId, expectedVersion), cancellationToken);
}
