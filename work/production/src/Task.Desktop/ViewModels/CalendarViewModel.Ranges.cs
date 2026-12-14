using System.Text.Json;
using Task.Desktop.TaskApi;
using Operation = System.Threading.Tasks.Task;

namespace Task.Desktop.ViewModels;

public sealed record CalendarRangeBar(CalendarItemViewModel Item, int Column, int Span, bool Starts, bool Ends, DateOnly VisibleStart)
{
    public string Label => $"{(Starts ? "" : "← ")}{Item.Title}{(Ends ? "" : " →")}";
    public string Hint => $"{Item.Title}, {Item.Source.LocalDate:dd.MM.yyyy} – {Item.Source.ScheduledEndDate:dd.MM.yyyy}. Стрелки перемещают период, Shift меняет начало, Ctrl — конец.";
}

public sealed record CalendarRangeWeek(CalendarAgendaDay[] Days)
{
    public IEnumerable<CalendarRangeBar> Bars
    {
        get
        {
            foreach (var item in Days.SelectMany(day => day.Items).DistinctBy(i => i.Id))
            {
                var start = item.Source.LocalDate;
                if (item.Source.ScheduledEndDate is not { } end || end <= start) continue;
                var left = start.DayNumber - Days[0].Day.Date.DayNumber;
                var right = end.DayNumber - Days[0].Day.Date.DayNumber;
                var column = Math.Max(0, left);
                yield return new(item, column, Math.Min(Days.Length - 1, right) - column + 1, left >= 0, right < Days.Length, Days[column].Day.Date);
            }
        }
    }
}

public sealed partial class CalendarViewModel
{
    public IEnumerable<CalendarRangeWeek> RangeWeeks => AgendaDays.Chunk(7).Select(days => new CalendarRangeWeek(days));
    public IEnumerable<CalendarRangeBar> WeekBars => RangeWeeks.SelectMany(week => week.Bars);

    internal static DesktopPatchTaskCommand MoveRange(DesktopTaskDto task, int days, string? edge)
    {
        if (task.Card is not { ScheduledDate: { } first, ScheduledEndDate: { } last } card)
            throw new ArgumentException("Период изменился. Обновите календарь.");
        var start = edge == "end" ? first : first.AddDays(days);
        var end = edge == "start" ? last : last.AddDays(days);
        if (end < start) throw new ArgumentException("Начало периода должно быть не позже окончания.");
        var instant = task.StartAtUtc;
        if (start != first && card.StartTimeLocal is { } time)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(card.ScheduleTimeZone!);
            var local = start.ToDateTime(time);
            if (zone.IsAmbiguousTime(local) || zone.IsInvalidTime(local))
                throw new ArgumentException("Выберите другое время начала из-за перевода часов.");
            instant = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
        }
        var patch = JsonSerializer.Serialize(new { scheduledDate = start, scheduledEndDate = end == start ? (DateOnly?)null : end });
        return new(task.Id, task.Version, startAtUtc: instant == task.StartAtUtc ? default : DesktopTaskField<DateTimeOffset?>.From(instant), cardPatch: patch);
    }

    private bool _moving;
    internal async Operation ShiftRangeAsync(CalendarRangeBar bar, int days, string? edge)
    {
        if (_moving || days == 0 || IsBusy || !IsActive || !CanRead || Editor != null || !_networkAvailable ||
            !_sessionAllowsWrites || AgendaTasks is not { } client || bar.Item.IsCompleted ||
            !(IsPersonal || _capabilities.Contains("Task.Update"))) return;
        _moving = true;
        try
        {
            var read = await client.GetTaskByIdAsync(bar.Item.Id, default);
            if (read is not DesktopTasksApiResult<DesktopTaskDto>.Succeeded { Value: var task }
                || task.Card?.ScheduledDate != bar.Item.Source.LocalDate || task.Card.ScheduledEndDate != bar.Item.Source.ScheduledEndDate
                || task.StartAtUtc != bar.Item.Source.StartAtUtc || !IsActive || !_sessionAllowsWrites)
            {
                AgendaActionMessage = "Проверьте изменения задачи и права доступа.";
                return;
            }
            var command = MoveRange(task, days, edge);
            var result = task.RecurrenceSeriesId != null && Recurrence != null
                ? await Recurrence.SaveInlineAsync(null, task, null, command, default)
                : await client.PatchTaskAsync(command, default);
            if (!IsActive) return;
            await LoadAsync(true, default);
            AgendaActionMessage = result is DesktopTaskWriteResult<DesktopTaskDto>.Succeeded
                ? "Период задачи изменён." : "Период не сохранён. Проверьте сроки, версию задачи и права доступа.";
        }
        catch (ArgumentException ex) { AgendaActionMessage = ex.Message; }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is InvalidOperationException or System.IO.IOException or System.Net.Http.HttpRequestException)
        { AgendaActionMessage = "Не удалось сохранить перенос. Обновите расписание."; }
        finally { _moving = false; }
    }
}
