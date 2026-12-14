using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;

namespace Task.Domain;

/// <summary>Immutable, versioned task-card values. References are checked in the write transaction.</summary>
public sealed record TaskCardContent
{
    public string? Description { get; init; }
    public Guid? ProjectId { get; init; }
    public Guid? ParentTaskId { get; init; }
    public Guid? RequesterUserId { get; init; }
    public Guid? PrimaryCounterpartyObjectId { get; init; }
    // Omitting an unset month preserves legacy command fingerprints and card JSON.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlanningMonth { get; init; }

    [JsonIgnore]
    public string? EffectivePlanningMonth =>
        PlanningMonth ?? (ScheduledDate ?? DeadlineDate)?.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static bool IsValidPlanningMonth(string? month) => month is null ||
        (month.Length == 7 && DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _));

    public DateOnly? ScheduledDate { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? ScheduledEndDate { get; init; }

    public bool Intersects(DateOnly first, DateOnly last) =>
        ScheduledDate <= last && (ScheduledEndDate ?? ScheduledDate) >= first;

    public DateOnly? ShiftedEnd(DateOnly? start) =>
        start is { } day && ScheduledDate is { } old && ScheduledEndDate is { } end
            ? day.AddDays(end.DayNumber - old.DayNumber) : null;

    public TimeOnly? StartTimeLocal { get; init; }
    public string? ScheduleTimeZone { get; init; }
    public int? PlannedDurationMinutes { get; init; }
    public DateOnly? DeadlineDate { get; init; }
    public string? DeadlineTimeZone { get; init; }
    // A command/read projection for the current user's preference. -1 is explicit opt-out.
    // Corporate persistence stores it separately from shared task content.
    public int? DeadlineReminderOffsetMinutes { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? DeadlineReminderTime { get; init; }
    public IReadOnlyList<Guid> AssigneeIds { get; init; } = [];
    public IReadOnlyList<Guid> WatcherIds { get; init; } = [];

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public static readonly IReadOnlySet<string> Fields = new HashSet<string>(StringComparer.Ordinal)
    {
        "description", "projectId", "parentTaskId", "requesterUserId", "primaryCounterpartyObjectId",
        "scheduledDate", "scheduledEndDate", "startTimeLocal", "scheduleTimeZone", "plannedDurationMinutes", "assigneeIds", "watcherIds",
        "deadlineDate", "deadlineTimeZone", "deadlineReminderOffsetMinutes", "planningMonth"
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
    public static TaskCardContent FromJson(string json) =>
        JsonSerializer.Deserialize<TaskCardContent>(json, JsonOptions) ?? throw new ArgumentException("Task card is required.");

    public TaskCardContent Apply(string? patch)
    {
        if (patch is null) return this;
        var values = JsonNode.Parse(ToJson())!.AsObject();
        foreach (var (key, value) in JsonNode.Parse(patch)!.AsObject())
        {
            if (!Fields.Contains(key)) throw new ArgumentException("Unsupported task card field.");
            values[key] = value?.DeepClone();
        }
        // Older clients send just the new start when moving or clearing a task.
        if (ScheduledEndDate.HasValue && !JsonNode.Parse(patch)!.AsObject().ContainsKey("scheduledEndDate"))
        {
            var moved = FromJson(values.ToJsonString()).ScheduledDate;
            values["scheduledEndDate"] = JsonSerializer.SerializeToNode(ShiftedEnd(moved));
        }
        try { return FromJson(values.ToJsonString()) with { DeadlineReminderTime = DeadlineReminderTime }; }
        catch (JsonException exception) { throw new ArgumentException("Invalid task card field.", exception); }
    }

    public void Validate(DateTimeOffset? startAtUtc)
        => Validate(startAtUtc, allowEarlierAmbiguousInstant: false);

    /// <summary>Explicit resolved overlap policy. Default validation still rejects ambiguous wall-clock input.</summary>
    public void Validate(DateTimeOffset? startAtUtc, bool allowEarlierAmbiguousInstant)
    {
        if (ScheduledEndDate is { } end && (ScheduledDate is null || end < ScheduledDate))
            throw new ArgumentException("Выберите начало периода не позже даты окончания.");
        if (!IsValidPlanningMonth(PlanningMonth)) throw new ArgumentException("Planning month must be yyyy-MM.");
        if (Description?.Length > 50000) throw new ArgumentException("Description is too long.");
        if (new[] { ProjectId, ParentTaskId, RequesterUserId, PrimaryCounterpartyObjectId }.Any(id => id == Guid.Empty))
            throw new ArgumentException("A related identifier is empty.");
        foreach (var ids in new[] { AssigneeIds, WatcherIds })
            if (ids is null || ids.Count > 100 || ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Count)
                throw new ArgumentException("Participants must be unique valid identifiers (maximum 100).");
        if (PlannedDurationMinutes is <= 0 or > 10080) throw new ArgumentException("Duration is outside the accepted range.");
        if (DeadlineReminderOffsetMinutes is < -1 or > 525600) throw new ArgumentException("Reminder interval is outside the accepted range.");
        if (DeadlineDate is not null && (DeadlineTimeZone is null || !TimeZoneInfo.TryFindSystemTimeZoneById(DeadlineTimeZone, out _)))
            throw new ArgumentException("A date-only deadline requires a time zone.");
        if (StartTimeLocal is not null)
        {
            if (ScheduledDate is null || string.IsNullOrWhiteSpace(ScheduleTimeZone))
                throw new ArgumentException("A local start requires a date and time zone.");
            TimeZoneInfo zone;
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(ScheduleTimeZone); }
            catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
            { throw new ArgumentException("Unknown schedule time zone.", e); }
            var local = ScheduledDate.Value.ToDateTime(StartTimeLocal.Value, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local) && !allowEarlierAmbiguousInstant)
                throw new ArgumentException("Local start is invalid or ambiguous in this time zone.");
            var resolved = zone.IsAmbiguousTime(local)
                ? new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).ToUniversalTime()
                : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
            if (startAtUtc != resolved)
                throw new ArgumentException("Local schedule and UTC start must agree.");
        }
        else if (ScheduledDate is not null && startAtUtc is not null)
            throw new ArgumentException("A date-only task cannot have a UTC start.");
    }
}
