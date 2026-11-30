using Task.Desktop.Calendar;
using Task.Desktop.TaskApi;
using Task.Desktop.Work;

namespace Task.Desktop.Notifications;

public enum ReminderUrgency { Normal, Soon, Urgent }

internal static class ReminderTiming
{
    internal static ReminderUrgency Evaluate(DateTimeOffset? at, DateOnly? day, TimeZoneInfo zone, DateTimeOffset now)
    {
        if (at <= now) return ReminderUrgency.Urgent;
        if (at is { } exact) day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(exact, zone).DateTime);
        if (day is null) return ReminderUrgency.Normal;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return (day.Value.DayNumber - today.DayNumber) switch
        {
            < 0 => ReminderUrgency.Urgent,
            <= 2 => ReminderUrgency.Soon,
            _ => ReminderUrgency.Normal,
        };
    }

    internal static ReminderUrgency ForTask(DesktopTaskDto task, DateTimeOffset now)
    {
        if (task.Priority == DesktopTaskPriority.Critical) return ReminderUrgency.Urgent;
        var zone = task.DeadlineAtUtc is null && task.Card?.DeadlineTimeZone is { } id
            && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var taskZone) ? taskZone : TimeZoneInfo.Local;
        return Evaluate(task.DeadlineAtUtc, task.Card?.DeadlineDate, zone, now);
    }

    internal static ReminderUrgency ForEvent(DesktopCalendarEvent item, DateTimeOffset now)
    {
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(item.TimeZoneId, out var eventZone) ? eventZone : TimeZoneInfo.Local;
        return Evaluate(item.StartAtUtc, item.EventDate, zone, now);
    }

    internal static async System.Threading.Tasks.Task<ReminderUrgency> ReadSourceAsync(
        DesktopNotification notice, IDesktopTasksApiClient tasks, IDesktopCalendarApiClient calendar, CancellationToken ct)
    {
        if (notice.SourceObjectId is not { } id) return ReminderUrgency.Normal;
        if (notice.SourceObjectType == "task" && await tasks.GetTaskByIdAsync(id, ct) is DesktopTasksApiResult<DesktopTaskDto>.Succeeded task)
            return ForTask(task.Value, DateTimeOffset.UtcNow);
        if (notice.SourceObjectType == "calendar_event" && await calendar.GetEventAsync(id, ct) is DesktopCalendarResult<DesktopCalendarEvent>.Succeeded item)
            return ForEvent(item.Value, DateTimeOffset.UtcNow);
        return ReminderUrgency.Normal;
    }
}
