using Task.Domain.Calendar;
using Task.Domain.Recurrence;

namespace Task.Application.Calendar;

public sealed record EventRepeat(RepeatPattern? Pattern, RecurrenceChangeScope Scope = RecurrenceChangeScope.ThisOccurrence,
    long Version = 0, Guid? SeriesId = null, Guid? RequestId = null);
public sealed record SeriesAttendee(Guid Id, CalendarAttendeeRole Role, CalendarAttendeeResponseStatus Response, DateTimeOffset? Responded);
public sealed record EventSeed(Guid? Project, string Title, string? Description, DateOnly Date, DateTimeOffset? Start,
    DateTimeOffset? End, string Zone, CalendarEventStatus Status, SeriesAttendee[] Users, SeriesAttendee[] Contacts)
{
    public CalendarEventTiming Timing(DateOnly date)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(Zone);
        DateTimeOffset? Shift(DateTimeOffset? instant)
        {
            if (!instant.HasValue || date == Date) return instant;
            var local = TimeZoneInfo.ConvertTime(instant.Value, zone).DateTime;
            return RecurrenceService.ResolveLocal(DateOnly.FromDateTime(local).AddDays(date.DayNumber - Date.DayNumber),
                TimeOnly.FromDateTime(local), Zone);
        }
        var start = Shift(Start);
        var end = Shift(End);
        if (end <= start) end = start + (End - Start);
        return CalendarEventTiming.Create(date, Start == null, start, end, Zone);
    }
}

public sealed record EventMember(DateOnly Key, int Version, bool Exception = false);
public sealed record EventWrite(Guid Id, int ExpectedVersion, EventSeed? Seed, DateOnly Day);

/// <summary>Occurrence keys survive individual moves and deletions. Only the current horizon is materialized.</summary>
public sealed class EventSeries
{
    public Guid FirstId { get; set; }
    public Guid Id { get; init; } = Guid.NewGuid();
    public required RepeatPattern Pattern { get; set; }
    public required EventSeed Seed { get; set; }
    public Dictionary<Guid, EventMember> Members { get; init; } = [];
    public long Revision { get; set; }
    public DateOnly? Through { get; set; }
    public int Shift { get; set; }
    public bool Closed { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public EventRepeat Info => new(Pattern, Version: Revision, SeriesId: Id);

    public List<EventWrite> Change(Guid id, int version, EventRepeat request, EventSeed? seed)
    {
        if (request.Version != Revision || !Enum.IsDefined(request.Scope))
            throw new CalendarEventConcurrencyException(id, version, version);
        Revision++;
        if (Members.Count == 0)
        {
            if (seed == null || request.Pattern == null || request.Pattern.Start != seed.Date)
                throw new ArgumentException("Проверьте начало повторений.");
            _ = Pattern.Rule();
            var key = Pattern.Preview().FirstOrDefault();
            if (key == default) throw new ArgumentException("Нет дат для этого правила.");
            FirstId = id;
            Members.Add(id, new(key, version + 1));
            return [new(id, version, seed, key), .. Extend(key.AddDays(Math.Min(62, DateOnly.MaxValue.DayNumber - key.DayNumber - 1)))];
        }
        if (!Members.TryGetValue(id, out var target)) throw new ArgumentException("Событие не входит в серию.");
        if (request.Scope == RecurrenceChangeScope.ThisOccurrence)
        {
            Members[id] = target with { Exception = true, Version = version + 1 };
            return [new(id, version, seed, seed?.Date ?? target.Key)];
        }
        var from = request.Scope == RecurrenceChangeScope.EntireSeries ? DateOnly.MinValue : target.Key;
        var items = Members.Where(m => m.Value.Key >= from && (!m.Value.Exception || m.Key == id)).ToArray();
        if (items.Length > 500) throw new ArgumentException("Выберите меньшую часть серии.");
        var changes = new List<EventWrite>();
        Closed = seed == null || request.Pattern == null;
        if (!Closed)
        {
            Pattern = request.Pattern!;
            _ = Pattern.Rule();
            Seed = seed!;
            Shift = Seed.Date.DayNumber - target.Key.DayNumber;
        }
        var dates = Closed ? [] : Dates(from, Through!.Value).ToHashSet();
        foreach (var (eventId, member) in items)
        {
            var keep = seed != null && (eventId == id || dates.Contains(member.Key));
            var expected = eventId == id ? version : member.Version;
            Members[eventId] = member with { Version = expected + 1, Exception = !keep };
            changes.Add(new(eventId, expected, keep ? seed : null, eventId == id && seed != null ? seed.Date : member.Key.AddDays(Shift)));
        }
        if (!Closed)
        {
            AddMissing(dates, changes);
            Closed = IsExhausted(Through.Value);
        }
        return changes;
    }

    // Past occurrences can belong to an older pattern after “this and following”.
    // Their number must not reduce the requested count of the new pattern.
    private bool IsExhausted(DateOnly through) => Pattern.Until <= through ||
        Pattern.Count is { } count && Dates(Pattern.Start, through).Take(count).Count() == count;

    private IEnumerable<DateOnly> Dates(DateOnly from, DateOnly through)
    {
        var start = from > Pattern.Start ? from : Pattern.Start;
        var rule = Pattern.Rule();
        while (start <= through)
        {
            var end = start.AddDays(Math.Min(365, through.DayNumber - start.DayNumber));
            foreach (var day in RecurrenceGenerator.GenerateDates(rule, start, end)) yield return day;
            start = end.AddDays(1);
        }
    }

    private void AddMissing(IEnumerable<DateOnly> dates, List<EventWrite> changes)
    {
        var seen = Members.Values.Select(m => m.Key).ToHashSet();
        foreach (var day in dates.Where(seen.Add))
        {
            if (changes.Count >= 500) throw new ArgumentException("Слишком много изменений в серии.");
            var id = Guid.NewGuid();
            Members.Add(id, new(day, 1));
            changes.Add(new(id, 0, Seed, day.AddDays(Shift)));
        }
    }

    public List<EventWrite> Extend(DateOnly target)
    {
        var start = Through?.AddDays(1) ?? Pattern.Start;
        if (Closed || target < start) return [];
        var through = start.AddDays(Math.Min(365, target.DayNumber - start.DayNumber));
        var changes = new List<EventWrite>();
        AddMissing(Dates(start, through), changes);
        Through = through;
        Closed = IsExhausted(through);
        return changes;
    }
}

public interface IEventSeriesStore
{
    EventRepeat? Repeat(Guid organization, Guid eventId);
    CalendarEvent WriteSeries(Guid organization, Guid actor, Guid id, int expected, EventRepeat request, EventSeed? seed);
    void ExtendEvents(DateOnly target, int limit);
}
