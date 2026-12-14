using System.Text.Json;
using Microsoft.Data.Sqlite;
using Task.Application.Calendar;
using Task.Desktop.Calendar;
using Task.Domain.Calendar;

namespace Task.Desktop.Personal;

public sealed partial class PersonalTaskStore
{
    private EventSeries? ReadEventSeries(Guid series, SqliteTransaction? tx)
    {
        using var c = Command("SELECT state FROM personal_event_series WHERE id=$id", tx, ("$id", series.ToString("D")));
        return c.ExecuteScalar() is string json ? JsonSerializer.Deserialize<EventSeries>(json, PlanningJson) : null;
    }

    private void PersistSeries(EventSeries state, List<EventWrite> changes, SqliteTransaction tx)
    {
        var now = _clock.GetUtcNow();
        var source = state.FirstId;
        var reminders = Reminders(tx).Where(r => r.TargetId == source && r.AbsoluteAt == null && r.State != "cancelled").ToArray();
        foreach (var change in changes)
        {
            var old = Event(change.Id, tx);
            if ((old?.Version ?? 0) != change.ExpectedVersion) throw new PersonalVersionConflictException();
            var next = change.ExpectedVersion + 1;
            if (change.Seed is not { } seed)
            {
                using var trash = Command("UPDATE personal_events SET version=$next,lifecycle='trashed' WHERE id=$id;", tx,
                    ("$next", next), ("$id", change.Id.ToString("D")));
                trash.ExecuteNonQuery();
                continue;
            }
            ValidateProjectLink(seed.Project, tx);
            var time = seed.Timing(change.Day);
            var saved = new DesktopCalendarEvent(change.Id, Guid.Empty, next, old?.CreatedAtUtc ?? now, now,
                seed.Project, seed.Title, seed.Description, time.EventDate, time.IsAllDay, time.StartAtUtc, time.EndAtUtc,
                time.TimeZoneId, seed.Status == CalendarEventStatus.Scheduled ? "scheduled" : "cancelled", [], $"\"v{next}\"", state.Info);
            using var save = Command("""
                INSERT INTO personal_events(id,version,payload,project_id,lifecycle) VALUES($id,$v,$payload,$project,'active')
                ON CONFLICT(id) DO UPDATE SET version=$v,payload=$payload,project_id=$project
                WHERE lifecycle='active' AND version=$expected;
                """, tx, ("$id", change.Id.ToString("D")), ("$v", next), ("$payload", JsonSerializer.Serialize(saved, PlanningJson)),
                ("$project", seed.Project?.ToString("D")), ("$expected", change.ExpectedVersion));
            if (save.ExecuteNonQuery() != 1) throw new PersonalVersionConflictException();
            if (old == null && change.Id != source)
                foreach (var reminder in reminders)
                    PersistReminder(reminder with
                    {
                        Id = Guid.NewGuid(),
                        Version = 1,
                        TargetId = change.Id,
                        State = "pending",
                        DeliveredAt = null,
                        LastDelivery = null,
                        DedupeKey = null,
                        DueAt = ReminderDue(reminder, saved.StartAtUtc, saved.EndAtUtc)
                    }, tx);
        }
        using var update = Command("INSERT INTO personal_event_series VALUES($id,$state) ON CONFLICT(id) DO UPDATE SET state=$state;", tx,
            ("$id", state.Id.ToString("D")), ("$state", JsonSerializer.Serialize(state, PlanningJson)));
        update.ExecuteNonQuery();
    }

    public void ExtendEvents(DateOnly target) => Locked(() =>
    {
        using var tx = _database.Connection.BeginTransaction();
        var ids = new List<Guid>();
        using (var query = Command("SELECT id FROM personal_event_series WHERE json_extract(state,'$.closed')=0 AND json_extract(state,'$.through')<$day LIMIT 50;",
            tx, ("$day", target.ToString("yyyy-MM-dd"))))
        using (var reader = query.ExecuteReader()) while (reader.Read()) ids.Add(Guid.Parse(reader.GetString(0)));
        foreach (var id in ids)
        {
            var state = ReadEventSeries(id, tx)!;
            PersistSeries(state, state.Extend(target), tx);
        }
        tx.Commit();
        return true;
    });
}
