using Task.Domain.Recurrence;

namespace Task.Application.Calendar;

public sealed record RepeatPattern(string Frequency, int Interval, int[] Weekdays, int[] MonthDays,
    int? MonthOfYear, int? WeekOfMonth, DateOnly Start, DateOnly? Until, int? Count)
{
    public static RepeatPattern From(RecurrenceDefinition d) =>
        new(d.Frequency, d.Interval, d.Weekdays, d.MonthDays, d.MonthOfYear, d.WeekOfMonth, d.OccurrenceStartDate, d.UntilDate, d.MaxOccurrences);

    public RecurrenceRule Rule() => RecurrenceRule.Create(Frequency switch
    {
        "daily" => RecurrenceFrequency.Daily,
        "weekly" => RecurrenceFrequency.Weekly,
        "monthly" => RecurrenceFrequency.Monthly,
        "yearly" => RecurrenceFrequency.Yearly,
        _ => throw new ArgumentException("Неизвестное правило повторения.")
    }, Interval, Weekdays, MonthDays, MonthOfYear, Start, null, Until, Count, WeekOfMonth);

    public RecurrenceDefinition Apply(RecurrenceDefinition value) => value with
    {
        Frequency = Frequency,
        Interval = Interval,
        Weekdays = Weekdays,
        MonthDays = MonthDays,
        MonthOfYear = MonthOfYear,
        WeekOfMonth = WeekOfMonth,
        OccurrenceStartDate = Start,
        UntilDate = Until,
        MaxOccurrences = Count
    };

    public IEnumerable<DateOnly> Preview()
    {
        var rule = Rule();
        var yielded = 0;
        var maximum = Math.Min(DateOnly.MaxValue.DayNumber - 32, Start.DayNumber + RecurrenceGenerator.MaxScanDays);
        for (var day = Start.DayNumber; day <= maximum && (Until == null || day <= Until.Value.DayNumber); day += 366)
        {
            foreach (var date in RecurrenceGenerator.GenerateDates(rule, DateOnly.FromDayNumber(day), DateOnly.FromDayNumber(Math.Min(day + 365, maximum))))
            {
                yield return date;
                if (++yielded == Count) yield break;
            }
        }
    }
}
