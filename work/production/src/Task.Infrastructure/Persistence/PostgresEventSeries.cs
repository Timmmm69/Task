using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Task.Application.Calendar;
using Task.Domain.Calendar;
using Task.Domain.Recurrence;

namespace Task.Infrastructure.Persistence;

public sealed partial class PostgresCalendarEventStore
{
    private static readonly JsonSerializerOptions SeriesJson = new(JsonSerializerDefaults.Web);

    public EventRepeat? Repeat(Guid organization, Guid eventId)
    {
        using var query = _dataSource.CreateCommand("SELECT state FROM calendar.event_series WHERE organization_id=$1 AND (state->'members') ? $2");
        query.Parameters.AddWithValue(organization);
        query.Parameters.AddWithValue(eventId.ToString("D"));
        return query.ExecuteScalar() is string json ? JsonSerializer.Deserialize<EventSeries>(json, SeriesJson)!.Info : null;
    }

    public CalendarEvent WriteSeries(Guid organization, Guid actor, Guid id, int expected, EventRepeat request, EventSeed? seed)
    {
        using var db = _dataSource.OpenConnection();
        using var tx = db.BeginTransaction();
        if (expected == 0)
        {
            using var guard = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended($1::text,1))", db, tx);
            guard.Parameters.AddWithValue(id);
            guard.ExecuteNonQuery();
        }
        using var query = new NpgsqlCommand("""
            SELECT state,owner_id FROM calendar.event_series
            WHERE organization_id=$1 AND (state->'members') ? $2 FOR UPDATE
            """, db, tx);
        query.Parameters.AddWithValue(organization);
        query.Parameters.AddWithValue(id.ToString("D"));
        EventSeries series;
        Guid owner = actor;
        using (var reader = query.ExecuteReader())
        {
            if (reader.Read())
            {
                series = JsonSerializer.Deserialize<EventSeries>(reader.GetString(0), SeriesJson)!;
                owner = reader.GetGuid(1);
                if (expected == 0 && owner == actor && series.FirstId == id)
                {
                    if (JsonSerializer.Serialize(series.Seed, SeriesJson) != JsonSerializer.Serialize(seed, SeriesJson)
                        || JsonSerializer.Serialize(series.Pattern, SeriesJson) != JsonSerializer.Serialize(request.Pattern, SeriesJson))
                        throw new ArgumentException("Изменились данные повторного запроса.");
                    return GetForUser(id, organization, actor) ?? throw new KeyNotFoundException();
                }
                if (request.SeriesId != series.Id || owner != actor && request.Scope != RecurrenceChangeScope.ThisOccurrence)
                    throw new KeyNotFoundException();
            }
            else
            {
                if (request.SeriesId != null || request.Pattern == null || seed == null) throw new KeyNotFoundException();
                series = new() { Seed = seed, Pattern = request.Pattern };
            }
        }
        var writes = series.Change(id, expected, request, seed);
        var result = Persist(db, tx, organization, actor, owner, series, writes, id);
        tx.Commit();
        return result!;
    }

    private CalendarEvent? Persist(NpgsqlConnection db, NpgsqlTransaction tx, Guid org, Guid actor, Guid owner,
        EventSeries series, List<EventWrite> writes, Guid? target)
    {
        CalendarEvent? result = null;
        foreach (var write in writes)
        {
            var now = DateTimeOffset.UtcNow;
            var current = write.ExpectedVersion == 0 ? null : Get(write.Id, org) ?? throw new KeyNotFoundException();
            if (current != null && current.Metadata.Version != write.ExpectedVersion)
            {
                if (write.Id == target) throw new CalendarEventConcurrencyException(write.Id, write.ExpectedVersion, current.Metadata.Version);
                series.Members[write.Id] = series.Members[write.Id] with { Exception = true };
                continue;
            }
            CalendarEvent item;
            if (write.Seed is not { } seed) item = current!.MoveToTrash(actor, now);
            else
            {
                var users = seed.Users.Select(u => EventAttendee.Create(u.Id, u.Role, u.Response, u.Responded));
                var contacts = seed.Contacts.Select(c => ContactAttendee.Create(c.Id, c.Role, c.Response, c.Responded));
                var timing = seed.Timing(write.Day);
                item = current == null
                    ? CalendarEvent.Create(write.Id, org, actor, seed.Project, seed.Title, seed.Description, timing, now, users, contacts)
                    : current.ApplyPatch(actor, now, seed.Project, seed.Title, seed.Description, timing, seed.Status, users, contacts);
            }
            if (current == null)
            {
                Insert(db, tx, item, true);
                if (write.Id != series.FirstId && !item.Timing.IsAllDay)
                    CopyOwnReminders(db, tx, item, series.FirstId, actor);
            }
            else
            {
                // Joining or changing a series is visible even if all event fields stayed the same.
                if (item.Metadata.Version == current.Metadata.Version)
                    item = CalendarEvent.Reconstitute(item.Metadata.RecordVisibleChange(actor, now), item.ProjectId,
                        item.Title, item.Description, item.Timing, item.Status, item.UserAttendees, item.ContactAttendees);
                Update(db, tx, item, current.Metadata.Version, true);
            }
            PostgresOccurrenceChanges.Publish(db, tx, "calendar_event", item.Metadata);
            series.Members[write.Id] = series.Members[write.Id] with { Version = item.Metadata.Version };
            if (write.Id == target) result = item;
        }
        using var save = new NpgsqlCommand("""
            INSERT INTO calendar.event_series(organization_id,id,owner_id,state) VALUES($1,$2,$3,$4)
            ON CONFLICT(organization_id,id) DO UPDATE SET state=EXCLUDED.state
            """, db, tx);
        save.Parameters.AddWithValue(org);
        save.Parameters.AddWithValue(series.Id);
        save.Parameters.AddWithValue(owner);
        save.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(series, SeriesJson));
        save.ExecuteNonQuery();
        return result;
    }

    private static void CopyOwnReminders(NpgsqlConnection db, NpgsqlTransaction tx, CalendarEvent item, Guid source, Guid actor)
    {
        // Recipient preferences are private. Absolute reminders belong only to their original date.
        using var cmd = new NpgsqlCommand("""
            WITH copies AS (
                INSERT INTO calendar.reminders(id,organization_id,target_object_id,recipient_user_id,
                    trigger_type,offset_minutes,next_trigger_at,created_by)
                SELECT gen_random_uuid(),organization_id,$4,recipient_user_id,trigger_type,offset_minutes,
                    CASE WHEN trigger_type IN ('before_start','at_start') THEN $5::timestamptz ELSE $6::timestamptz END
                        - make_interval(mins => coalesce(offset_minutes,0)), $3
                FROM calendar.reminders
                WHERE organization_id=$1 AND target_object_id=$2 AND recipient_user_id=$3
                    AND managed_source IS NULL AND trigger_type<>'absolute' AND status NOT IN ('expired','cancelled')
                    AND iam.permission_available($1,$3,'reminder.manageown') AND iam.object_allowed($1,$2,$3,'calendar.read')
                RETURNING id, organization_id, next_trigger_at
            )
            INSERT INTO calendar.reminder_occurrences(id,organization_id,reminder_id,due_at,next_attempt_at,idempotency_key)
            SELECT gen_random_uuid(),organization_id,id,next_trigger_at,next_trigger_at,id::text||'|series' FROM copies;
            """, db, tx);
        cmd.Parameters.AddWithValue(item.Metadata.OrganizationId);
        cmd.Parameters.AddWithValue(source);
        cmd.Parameters.AddWithValue(actor);
        cmd.Parameters.AddWithValue(item.Metadata.Id);
        cmd.Parameters.AddWithValue(item.Timing.StartAtUtc!.Value);
        cmd.Parameters.AddWithValue(item.Timing.EndAtUtc!.Value);
        cmd.ExecuteNonQuery();
    }

    public void ExtendEvents(DateOnly target, int limit)
    {
        using var db = _dataSource.OpenConnection();
        using var tx = db.BeginTransaction();
        using var select = new NpgsqlCommand("""
            SELECT organization_id,owner_id,state FROM calendar.event_series
            WHERE state->>'closed'='false' AND state->>'through'<$1 ORDER BY state->>'through'
            LIMIT $2 FOR UPDATE SKIP LOCKED
            """, db, tx);
        select.Parameters.AddWithValue(target.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        select.Parameters.AddWithValue(limit);
        var batch = new List<(Guid Org, Guid Owner, EventSeries Series)>();
        using (var r = select.ExecuteReader())
            while (r.Read()) batch.Add((r.GetGuid(0), r.GetGuid(1), JsonSerializer.Deserialize<EventSeries>(r.GetString(2), SeriesJson)!));
        foreach (var (org, actor, series) in batch)
        {
            tx.Save("generate_event");
            try { Persist(db, tx, org, actor, actor, series, series.Extend(target), null); }
            catch (Exception e) when (e is KeyNotFoundException or ArgumentException) { tx.Rollback("generate_event"); }
        }
        tx.Commit();
    }
}
