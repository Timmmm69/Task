using System.Text.Json;
using Task.Application.Calendar;
using Task.Domain;
using Task.Domain.Calendar;
using Task.Domain.Recurrence;

namespace Task.Tests;

public sealed partial class PostgresProductApiTests
{
    [RequiresPostgresFact]
    public void PostgresRepeat_RangesAndEventSeriesUseRuntimePermissions()
    {
        using var db = Database.Create()!;
        GrantRecurrenceDocumentPermissions(db);
        var day = new DateOnly(2026, 12, 14);
        var task = TaskAggregate.Create(Guid.NewGuid(), db.Organization, db.User, "Отчёт", DateTimeOffset.UtcNow,
            content: new() { ScheduledDate = day, ScheduledEndDate = day.AddDays(4), DeadlineDate = day.AddDays(7), DeadlineTimeZone = "UTC" });
        db.Runtime.CreateTaskStore().Add(task);
        var query = new ScheduleQueryService(db.ApiRuntime.CreateScheduleStore());
        var from = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        var item = Assert.Single(query.GetSchedule(db.Organization, from, from.AddDays(1), "UTC", null, null, null, db.User).Items);
        Assert.Equal(day.AddDays(4), item.ScheduledEndDate);
        Assert.Empty(query.GetSchedule(db.Organization, from.AddDays(3), from.AddDays(4), "UTC", null, null, null, db.User).Items);
        var series = new RecurrenceService(db.ApiRuntime.CreateRecurrenceStore());
        var definition = new RecurrenceDefinition
        {
            Frequency = "monthly",
            Interval = 1,
            MonthDays = [14],
            OccurrenceStartDate = day,
            TimeZone = "UTC",
            Plan = new(4, 7, null, "UTC"),
            SourceTaskId = task.Metadata.Id,
            SourceTaskVersion = 1,
            Template = new() { Title = task.Title, AuthorUserId = db.User }
        };
        series.Create(db.Organization, db.User, "inline-monthly", JsonSerializer.Serialize(definition, RecurrenceService.JsonOptions));
        var records = series.GetOccurrences(db.Organization, Assert.Single(series.List(db.Organization)).Id);
        Assert.Equal(3, records.Count);
        Assert.Contains(records, o => o.TaskId == task.Metadata.Id);
        var next = db.Runtime.CreateTaskStore().Get(records.Single(o => o.LocalDate.Month == 1).TaskId, db.Organization)!;
        Assert.Equal(new DateOnly(2027, 1, 18), next.Content.ScheduledEndDate);
        Assert.Equal(new DateOnly(2027, 1, 21), next.Content.DeadlineDate);
        var seriesRow = Assert.Single(series.List(db.Organization));
        var scope = new OccurrenceEdit(next.Metadata.Id, next.Metadata.Version, RecurrenceChangeScope.ThisAndFuture, true);
        series.Patch(db.Organization, db.User, seriesRow.Id, seriesRow.Version, "trash-following",
            JsonSerializer.Serialize(new { edit = scope }, RecurrenceService.JsonOptions));
        Assert.Equal(EntityLifecycleState.Active, db.Runtime.CreateTaskStore().Get(task.Metadata.Id, db.Organization)!.Metadata.LifecycleState);
        Assert.All(series.GetOccurrences(db.Organization, seriesRow.Id).Where(o => o.TaskId != task.Metadata.Id),
            o => Assert.True(o.Skipped));
        var events = (IEventSeriesStore)db.ApiRuntime.CreateCalendarEventStore();
        var pattern = new RepeatPattern("weekly", 1, [1], [], null, null, day, null, 3);
        var seed = new EventSeed(null, "Планёрка", null, day, null, null, "UTC", CalendarEventStatus.Scheduled, [], []);
        var id = Guid.NewGuid();
        var saved = events.WriteSeries(db.Organization, db.User, id, 0, new(pattern), seed);
        Assert.Equal(3, db.Count("calendar.events"));
        var replay = events.WriteSeries(db.Organization, db.User, id, 0, new(pattern), seed);
        Assert.Equal(id, replay.Metadata.Id);
        Assert.Equal(3, db.Count("calendar.events"));
        var info = events.Repeat(db.Organization, id)!;
        Assert.Throws<KeyNotFoundException>(() => events.WriteSeries(db.Organization, db.OtherUser, id, 1,
            info with { Scope = RecurrenceChangeScope.EntireSeries }, seed));
        events.WriteSeries(db.Organization, db.User, id, saved.Metadata.Version, info, seed with { Title = "Перенос", Date = day.AddDays(1) });
        Assert.Throws<CalendarEventConcurrencyException>(() => events.WriteSeries(db.Organization, db.User, id, 1, info, seed));
        Assert.Equal(3, db.Count("calendar.events"));
        var beforeReminders = db.Count("calendar.reminders");
        var meeting = CalendarEvent.Create(Guid.NewGuid(), db.Organization, db.User, null, "Встреча", null,
            CalendarEventTiming.Create(day, false, from.AddDays(-2), from.AddDays(-2).AddHours(1), "UTC"),
            DateTimeOffset.UtcNow, [], []);
        db.Runtime.CreateCalendarEventStore().Add(meeting);
        db.Sql("""
            INSERT INTO calendar.reminders(id,organization_id,target_object_id,recipient_user_id,trigger_type,next_trigger_at,created_by)
            VALUES(gen_random_uuid(),$1,$2,$3,'at_start',$4,$3)
            """, db.Organization, meeting.Metadata.Id, db.User, from.AddDays(-2));
        events.WriteSeries(db.Organization, db.User, meeting.Metadata.Id, 1, new(pattern),
            seed with { Start = meeting.Timing.StartAtUtc, End = meeting.Timing.EndAtUtc, Title = meeting.Title });
        Assert.Equal(beforeReminders + 3, db.Count("calendar.reminders"));
        Assert.Equal(6, db.Count("calendar.events"));
    }
}
