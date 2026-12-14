using System.Globalization;
using System.Text.Json.Nodes;
using Task.Desktop.TaskApi;
using Task.Domain;

namespace Task.Desktop.ViewModels;

public sealed class TaskPersonSelection : ViewModelBase
{
    private bool _selected;
    public TaskPersonSelection(Guid id, string name, bool selected) { Id = id; Name = name; _selected = selected; }
    public Guid Id { get; }
    public string Name { get; }
    public bool Selected { get => _selected; set => SetProperty(ref _selected, value); }
}

public sealed class TaskCardEditor : ViewModelBase
{
    private TaskCardContent _source;
    private string _description, _date, _duration, _planningMonthText, _search = "";
    private bool _derivePlanningMonth;
    private TaskChoice? _project, _parent, _requester, _counterparty;
    private IReadOnlyList<TaskChoice> _projects = [], _tasks = [], _people = [], _counterparties = [];
    private IReadOnlyList<TaskPersonSelection> _assignees = [], _watchers = [];
    private string? _message;
    private readonly DateTimeOffset? _originalStart;
    private readonly bool _personal;
    private DateTimeOffset? _currentStart;
    private bool _canAssign, _canWatch;
    private bool _updatingOptions;
    public event Action? Changed;
    public TimeZoneInfo? ScheduleZone { get; set; }
    public DateOnly? DeadlineDate { get; set; }
    public string? DeadlineTimeZone { get; set; }
    public int? DeadlineReminderOffsetMinutes { get; set; }
    public string? DeadlineReminderTime { get; set; }
    public TaskCardEditor(TaskCardContent? source, DateTimeOffset? originalStart = null, bool personal = false)
    {
        _personal = personal;
        _originalStart = originalStart; _currentStart = originalStart;
        _source = source ?? new();
        DeadlineDate = _source.DeadlineDate; DeadlineTimeZone = _source.DeadlineTimeZone;
        DeadlineReminderOffsetMinutes = _source.DeadlineReminderOffsetMinutes;
        DeadlineReminderTime = _source.DeadlineReminderTime;
        _description = _source.Description ?? "";
        _date = _source.ScheduledDate?.ToString("dd.MM.yyyy") ?? "";
        _endDate = _source.ScheduledEndDate?.ToString("dd.MM.yyyy") ?? "";
        _duration = _source.PlannedDurationMinutes?.ToString(CultureInfo.InvariantCulture) ?? "";
        _derivePlanningMonth = _source.PlanningMonth is null;
        _planningMonthText = _source.EffectivePlanningMonth ?? DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        SetOptions(new JsonObject());
    }
    public string Description { get => _description; set { if (SetProperty(ref _description, value)) Changed?.Invoke(); } }
    public string Date { get => _date; set { if (SetProperty(ref _date, value)) { OnPropertyChanged(nameof(CalendarDate)); OnPropertyChanged(nameof(DisplayedDate)); Changed?.Invoke(); } } }
    private string _endDate;
    public string EndDate { get => _endDate; set { if (SetProperty(ref _endDate, value)) Changed?.Invoke(); } }
    public DateTime? CalendarDate
    {
        get => DateOnly.TryParseExact(Date.Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day.ToDateTime(TimeOnly.MinValue) : null;
        set { if (IsDateOnly && value.HasValue) Date = value.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture); }
    }
    public void SelectRelativeDay(int offset, DateTimeOffset? now = null)
    {
        if (!IsDateOnly) return;
        var local = TimeZoneInfo.ConvertTime(now ?? DateTimeOffset.UtcNow, ScheduleZone ?? TimeZoneInfo.Local);
        CalendarDate = local.Date.AddDays(offset);
        EndDate = "";
    }
    public void SelectWeek(int offset)
    {
        if (!IsDateOnly) return;
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, ScheduleZone ?? TimeZoneInfo.Local).Date;
        var first = today.AddDays(7 * offset - ((int)today.DayOfWeek + 6) % 7);
        CalendarDate = first;
        EndDate = first.AddDays(6).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    }
    public string Duration { get => _duration; set { if (SetProperty(ref _duration, value)) Changed?.Invoke(); } }
    public bool DerivePlanningMonth { get => _derivePlanningMonth; set { if (SetProperty(ref _derivePlanningMonth, value)) Changed?.Invoke(); } }
    public string PlanningMonthText { get => _planningMonthText; set { if (SetProperty(ref _planningMonthText, value)) Changed?.Invoke(); } }
    public string Search { get => _search; set => SetProperty(ref _search, value); }
    public string? Message { get => _message; set => SetProperty(ref _message, value); }
    public TaskChoice? Project { get => _project; set { if (!_updatingOptions && SetProperty(ref _project, value ?? new(null, "Не указано"))) Changed?.Invoke(); } }
    public TaskChoice? Parent { get => _parent; set { if (!_updatingOptions && SetProperty(ref _parent, value ?? new(null, "Не указано"))) { OnPropertyChanged(nameof(HasParent)); Changed?.Invoke(); } } }
    public bool HasParent => Parent?.Id.HasValue == true;
    public void SeedProject(Guid id, string name) { Project = new(id, name); SetOptions(new JsonObject()); }
    public void SeedParent(Guid id, string name) { Parent = new(id, name); SetOptions(new JsonObject()); }
    public TaskChoice? Requester { get => _requester; set { if (SetProperty(ref _requester, value)) Changed?.Invoke(); } }
    public TaskChoice? Counterparty { get => _counterparty; set { if (!_updatingOptions && SetProperty(ref _counterparty, value)) Changed?.Invoke(); } }
    public IReadOnlyList<TaskChoice> Projects => _projects;
    public IReadOnlyList<TaskChoice> Tasks => _tasks;
    public IReadOnlyList<TaskChoice> People => _people;
    public IReadOnlyList<TaskChoice> Counterparties => _counterparties;
    public IReadOnlyList<TaskPersonSelection> Assignees => _assignees;
    public IReadOnlyList<TaskPersonSelection> Watchers => _watchers;
    public bool CanAssign { get => _canAssign; set => SetProperty(ref _canAssign, value); }
    public bool CanWatch { get => _canWatch; set => SetProperty(ref _canWatch, value); }
    public bool IsDateOnly => _currentStart is null;
    public string DateHint => IsDateOnly
        ? "ДД.ММ.ГГГГ. Для одного дня заполните только поле «С»."
        : "День определяется временем начала. Чтобы выбрать только день, очистите поле «Точное время начала».";
    // Keep the original day draft when a precise start temporarily takes precedence.
    public string DisplayedDate
    {
        get
        {
            if (_currentStart is not { } instant) return Date;
            var day = instant == _originalStart && _source.ScheduledDate is { } original
                ? original : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, ScheduleZone ?? TimeZoneInfo.Local).DateTime);
            return day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        }
        set { if (IsDateOnly) Date = value; }
    }

    public void UpdateStart(DateTimeOffset? start)
    {
        if (_currentStart != start)
        {
            _currentStart = start;
            OnPropertyChanged(nameof(DisplayedDate));
        }
        OnPropertyChanged(nameof(IsDateOnly));
        OnPropertyChanged(nameof(DateHint));
    }

    public void SetOptions(JsonObject options)
    {
        IReadOnlyList<TaskChoice> Choices(string key, Guid? selected, TaskChoice? current = null)
        {
            var values = (options[key]?.AsArray() ?? []).Select(n => new TaskChoice(Guid.Parse(n!["id"]!.ToString()), n["name"]!.ToString())).ToList();
            if (selected.HasValue && values.All(v => v.Id != selected)) values.Insert(0, new(selected, current?.Name ?? "Текущее значение (вне результатов поиска)"));
            values.Insert(0, new(null, "Не указано")); return values;
        }
        var project = _project is null ? _source.ProjectId : _project.Id; var parent = _parent is null ? _source.ParentTaskId : _parent.Id;
        var requester = _requester is null ? _source.RequesterUserId : _requester.Id; var counterparty = _counterparty is null ? _source.PrimaryCounterpartyObjectId : _counterparty.Id;
        _projects = Choices("projects", project, _project); _tasks = Choices("tasks", parent, _parent); _people = Choices("people", requester); _counterparties = Choices("counterparties", counterparty, _counterparty);
        _project = _projects.First(v => v.Id == project); _parent = _tasks.First(v => v.Id == parent); _requester = _people.First(v => v.Id == requester); _counterparty = _counterparties.First(v => v.Id == counterparty);
        IReadOnlyList<TaskPersonSelection> SelectPeople(IReadOnlyList<TaskPersonSelection> existing, IReadOnlyList<Guid> original)
        {
            var selected = existing.Count == 0 ? original.ToHashSet() : existing.Where(p => p.Selected).Select(p => p.Id).ToHashSet();
            var names = _people.Where(p => p.Id.HasValue).ToDictionary(p => p.Id!.Value, p => p.Name);
            foreach (var id in selected) names.TryAdd(id, existing.FirstOrDefault(p => p.Id == id)?.Name ?? "Участник вне результатов поиска");
            return names.Select(p => { var item = new TaskPersonSelection(p.Key, p.Value, selected.Contains(p.Key)); item.PropertyChanged += (_, _) => Changed?.Invoke(); return item; }).ToArray();
        }
        _assignees = SelectPeople(_assignees, _source.AssigneeIds); _watchers = SelectPeople(_watchers, _source.WatcherIds);
        // ItemsSource replacement can synchronously write null back through SelectedItem.
        // Keep the user's current relation while WPF reconciles the new collections.
        _updatingOptions = true;
        try { foreach (var name in new[] { nameof(Projects), nameof(Tasks), nameof(People), nameof(Counterparties), nameof(Project), nameof(Parent), nameof(HasParent), nameof(Requester), nameof(Counterparty), nameof(Assignees), nameof(Watchers) }) OnPropertyChanged(name); }
        finally { _updatingOptions = false; }
        Message = options.Any(p => p.Key.EndsWith("HasMore") && p.Value?.GetValue<bool>() == true) ? "Показаны первые 200 результатов. Уточните поиск." : null;
    }

    public TaskCardContent Build(DateTimeOffset? start) => Build(start, out _);

    internal TaskCardContent Build(DateTimeOffset? start, out string? invalidField)
    {
        invalidField = null;
        DateOnly? date = null; int? duration = null;
        if (!string.IsNullOrWhiteSpace(Date))
        {
            if (!DateOnly.TryParseExact(Date.Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                invalidField = nameof(Date);
                throw new ArgumentException("Дата: ДД.ММ.ГГГГ.");
            }
            date = parsed;
        }
        if (!string.IsNullOrWhiteSpace(Duration))
        {
            if (!int.TryParse(Duration, out var parsed) || parsed is < 1 or > 10080)
            {
                invalidField = nameof(Duration);
                throw new ArgumentException("Длительность: от 1 до 10080 минут.");
            }
            duration = parsed;
        }
        var planningMonth = DerivePlanningMonth ? null : PlanningMonthText;
        if (!DerivePlanningMonth && (string.IsNullOrEmpty(planningMonth) || !TaskCardContent.IsValidPlanningMonth(planningMonth)))
        {
            invalidField = nameof(PlanningMonthText);
            throw new ArgumentException("Плановый месяц: ГГГГ-ММ.");
        }
        // Exact start owns the local schedule tuple; a date alone remains an all-day planning date.
        var effectiveZone = ScheduleZone ?? TimeZoneInfo.Local;
        var local = start is { } instant ? TimeZoneInfo.ConvertTime(instant, effectiveZone) : (DateTimeOffset?)null;
        var preserveSchedule = start == _originalStart && start is not null;
        var zone = TimeZoneInfo.TryConvertWindowsIdToIanaId(effectiveZone.Id, out var iana) ? iana : effectiveZone.Id;
        // The existing server contract rejects ambiguous wall-clock fields.
        // Keep the explicit UTC instant from a selected slot without inventing a new DST write policy.
        var utcOnly = ScheduleZone is not null && local is { } at && effectiveZone.IsAmbiguousTime(at.DateTime);
        DateOnly? end = null;
        if (!string.IsNullOrWhiteSpace(EndDate))
        {
            if (!DateOnly.TryParseExact(EndDate.Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedEnd))
            {
                invalidField = nameof(EndDate);
                throw new ArgumentException("Введите дату окончания в формате ДД.ММ.ГГГГ.");
            }
            end = parsedEnd;
        }
        var content = _source with
        {
            PlanningMonth = planningMonth,
            DeadlineDate = DeadlineDate,
            DeadlineTimeZone = DeadlineTimeZone,
            DeadlineReminderOffsetMinutes = DeadlineReminderOffsetMinutes,
            DeadlineReminderTime = DeadlineReminderTime,
            Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
            ProjectId = Project?.Id,
            ParentTaskId = Parent?.Id,
            RequesterUserId = Requester?.Id,
            PrimaryCounterpartyObjectId = Counterparty?.Id,
            ScheduledEndDate = end,
            ScheduledDate = utcOnly ? null : preserveSchedule ? _source.ScheduledDate : local is null ? date : DateOnly.FromDateTime(local.Value.DateTime),
            StartTimeLocal = utcOnly ? null : preserveSchedule ? _source.StartTimeLocal : local is null ? null : TimeOnly.FromDateTime(local.Value.DateTime),
            ScheduleTimeZone = utcOnly ? null : preserveSchedule ? _source.ScheduleTimeZone : local is null ? null : zone,
            PlannedDurationMinutes = duration,
            AssigneeIds = Assignees.Where(p => p.Selected).Select(p => p.Id).ToArray(),
            WatcherIds = Watchers.Where(p => p.Selected).Select(p => p.Id).ToArray()
        };
        content.Validate(start, allowEarlierAmbiguousInstant: _personal); return content;
    }
    public string? Patch(TaskCardContent value)
    {
        var before = JsonNode.Parse(_source.ToJson())!.AsObject(); var after = JsonNode.Parse(value.ToJson())!.AsObject();
        var patch = new JsonObject();
        foreach (var key in TaskCardContent.Fields)
            if (!JsonNode.DeepEquals(before[key], after[key])) patch[key] = after[key]?.DeepClone();
        return patch.Count == 0 ? null : patch.ToJsonString();
    }
    internal void RebaseSource(TaskCardContent? source) => _source = source ?? new();
}
