using System.Collections.ObjectModel;
using Task.Desktop.Analytics;
using System.Globalization;
using Task.Desktop.Calendar;

namespace Task.Desktop.ViewModels;

public enum CalendarScreenState { Inactive, Loading, Loaded, Empty, Refreshing, Error, Forbidden, SessionEnded }
public enum CalendarViewMode { Day, Week, Month }
public sealed record CalendarHourMarker(string Label, double Top);
public sealed record CalendarEventStatusOption(string Value, string Label);
public sealed record CalendarProjectChoice(Guid? Id, string Name);

public sealed class CalendarItemViewModel : ViewModelBase
{
    private static readonly CultureInfo RussianCulture = CultureInfo.GetCultureInfo("ru-RU");
    private bool _isSelected;
    public CalendarItemViewModel(DesktopScheduleItem source, DesktopScheduleConflict? conflict, TimeZoneInfo? timeZone = null)
    {
        Source = source;
        TypeText = source.ItemType == DesktopScheduleItemType.CalendarEvent ? "Событие" : source.RecurrenceSeriesId.HasValue ? "Повторяющаяся задача" : "Задача";
        var zone = timeZone ?? TimeZoneInfo.Local;
        string Time(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, zone).ToString("HH:mm");
        TimeText = source.IsAllDay ? source.ItemType == DesktopScheduleItemType.CalendarEvent ? "Весь день" : "Без времени" : source.StartAtUtc is null
            ? source.EndAtUtc.HasValue ? $"Срок {Time(source.EndAtUtc.Value)}" : "Без времени"
            : source.EndAtUtc.HasValue ? $"{Time(source.StartAtUtc.Value)}–{Time(source.EndAtUtc.Value)}" : Time(source.StartAtUtc.Value);
        if (source.ScheduledEndDate is { } last)
            TimeText = $"{source.LocalDate:dd.MM.yyyy} – {last:dd.MM.yyyy}" + (source.StartAtUtc == null ? "" : $" · {TimeText}");
        CompactTimeText = source.StartAtUtc is { } startAtUtc ? Time(startAtUtc)
            : source.EndAtUtc is { } endAtUtc ? Time(endAtUtc) : TimeText;
        StatusText = source.Status switch
        {
            "scheduled" => "Запланировано",
            "cancelled" => "Отменено",
            "new" => "Новая",
            "in_progress" => "В работе",
            "review" => "На проверке",
            "completed" => "Завершена",
            _ => source.Status,
        };
        PriorityText = source.Priority switch
        {
            DesktopCalendarPriority.Low => "Низкий приоритет",
            DesktopCalendarPriority.Normal => "Обычный приоритет",
            DesktopCalendarPriority.High => "Высокий приоритет",
            DesktopCalendarPriority.Critical => "Критический приоритет",
            _ => null,
        };
        ConflictText = conflict?.Severity switch
        {
            DesktopConflictSeverity.Blocking => "Пересечение от 30 минут",
            DesktopConflictSeverity.Warning => "Предупреждение о пересечении расписания",
            DesktopConflictSeverity.Info => "Пересечение расписания",
            _ => null,
        };
        AutomationName = string.Join(". ", new[] { TypeText, source.Title, TimeText, StatusText, PriorityText, ConflictText }.Where(x => x is not null));
    }
    public DesktopScheduleItem Source { get; }
    public Guid Id => Source.ObjectId;
    public string Title => Source.Title;
    public string? Description => Source.Description;
    public string TypeText { get; }
    public string TimeText { get; }
    public string CompactTimeText { get; }
    public string StatusText { get; }
    public string? PriorityText { get; }
    public string? ConflictText { get; }
    public bool HasConflict => ConflictText is not null;
    public bool IsCalendarEvent => Source.ItemType == DesktopScheduleItemType.CalendarEvent;
    public bool IsTimelineCandidate => !Source.IsAllDay && (Source.StartAtUtc.HasValue || Source.EndAtUtc.HasValue);
    public bool IsHighPriority => Source.Priority is DesktopCalendarPriority.High or DesktopCalendarPriority.Critical;
    public bool IsCompleted => Source.Status is "completed" or "cancelled";
    public bool IsSelected { get => _isSelected; internal set => SetProperty(ref _isSelected, value); }
    public string AutomationName { get; }

    internal bool AppearsOn(DateOnly date, TimeZoneInfo timeZone)
    {
        if (Source.ScheduledEndDate is { } end) return date >= Source.LocalDate && date <= end;
        if (Source.IsAllDay || Source.StartAtUtc is null || Source.EndAtUtc is null) return Source.LocalDate == date;
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Source.StartAtUtc.Value, timeZone).DateTime);
        var lastInstant = Source.EndAtUtc.Value.AddTicks(-1);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(lastInstant, timeZone).DateTime);
        return date >= first && date <= last;
    }
}

public sealed class CalendarTimelineItemViewModel
{
    private const double HourHeight = 69d;

    public CalendarTimelineItemViewModel(CalendarItemViewModel item, DateOnly date, TimeZoneInfo timeZone)
    {
        Item = item;
        var source = item.Source;
        var fallbackEnd = source.EndAtUtc ?? source.StartAtUtc!.Value.AddMinutes(45);
        var fallbackStart = source.StartAtUtc ?? fallbackEnd.AddMinutes(-30);
        var localStart = TimeZoneInfo.ConvertTime(fallbackStart, timeZone);
        var localEnd = TimeZoneInfo.ConvertTime(fallbackEnd, timeZone);
        var day = date.ToDateTime(TimeOnly.MinValue);
        var startMinutes = localStart.Date < day ? 0d : localStart.TimeOfDay.TotalMinutes;
        var endMinutes = localEnd.Date > day ? 24d * 60d : localEnd.TimeOfDay.TotalMinutes;
        if (endMinutes <= startMinutes) endMinutes = Math.Min(24d * 60d, startMinutes + 30d);
        TimelineTop = startMinutes / 60d * HourHeight;
        TimelineHeight = Math.Max(48d, (endMinutes - startMinutes) / 60d * HourHeight - 5d);
        // Lane occupancy follows the rendered card, including its minimum readable height.
        TimelineEnd = Math.Max(endMinutes / 60d * HourHeight, TimelineTop + TimelineHeight + 4d);
    }

    public CalendarItemViewModel Item { get; }
    public double TimelineTop { get; }
    public double TimelineHeight { get; }
    internal double TimelineEnd { get; }
    public int TimelineLane { get; internal set; }
    public int TimelineLaneCount { get; internal set; } = 1;
}

public sealed class CalendarDayViewModel : ViewModelBase
{
    private const double HourHeight = 69d;
    private readonly TimeZoneInfo _timeZone;
    private bool _isToday;
    private bool _isSelectedDate;
    private bool _showCurrentTime;
    private string _currentTimeText = string.Empty;
    private double _currentTimeTop;

    public CalendarDayViewModel(
        DateOnly date,
        IEnumerable<CalendarItemViewModel> items,
        bool isCurrentMonth = true,
        TimeZoneInfo? timeZone = null,
        DateTimeOffset? now = null)
    {
        Date = date;
        Items = items.OrderBy(x => x.Source.IsAllDay ? 0 : 1).ThenBy(x => x.Source.StartAtUtc).ToArray();
        Header = date.ToDateTime(TimeOnly.MinValue).ToString("ddd, d MMM", CultureInfo.GetCultureInfo("ru-RU"));
        DayName = date.ToDateTime(TimeOnly.MinValue).ToString("ddd", CultureInfo.GetCultureInfo("ru-RU"));
        DayNumberText = date.Day.ToString(CultureInfo.InvariantCulture);
        IsCurrentMonth = isCurrentMonth;
        var zone = timeZone ?? TimeZoneInfo.Local;
        _timeZone = zone;
        TimelineItems = Items.Where(item => item.IsTimelineCandidate)
            .Select(item => new CalendarTimelineItemViewModel(item, date, zone))
            .OrderBy(item => item.TimelineTop)
            .ThenBy(item => item.Item.Title, StringComparer.CurrentCulture)
            .ToArray();
        AssignTimelineLanes(TimelineItems);
        AllDayItems = Items.Where(item => !item.IsTimelineCandidate).ToArray();
        UpdateCurrentTime(now ?? DateTimeOffset.UtcNow);
    }
    public DateOnly Date { get; }
    public string Header { get; }
    public string DayName { get; }
    public string DayNumberText { get; }
    public IReadOnlyList<CalendarItemViewModel> Items { get; }
    public IReadOnlyList<CalendarTimelineItemViewModel> TimelineItems { get; }
    public IReadOnlyList<CalendarItemViewModel> AllDayItems { get; }
    public bool IsToday { get => _isToday; private set => SetProperty(ref _isToday, value); }
    public bool IsCurrentMonth { get; }
    public bool IsSelectedDate { get => _isSelectedDate; internal set => SetProperty(ref _isSelectedDate, value); }
    public bool ShowCurrentTime { get => _showCurrentTime; private set => SetProperty(ref _showCurrentTime, value); }
    public string CurrentTimeText { get => _currentTimeText; private set => SetProperty(ref _currentTimeText, value); }
    public double CurrentTimeTop { get => _currentTimeTop; private set => SetProperty(ref _currentTimeTop, value); }
    public string AutomationName => $"{Header}. {Items.Count} элементов расписания.";

    internal void UpdateCurrentTime(DateTimeOffset now)
    {
        var localNow = TimeZoneInfo.ConvertTime(now, _timeZone);
        IsToday = DateOnly.FromDateTime(localNow.DateTime) == Date;
        ShowCurrentTime = IsToday;
        CurrentTimeText = localNow.ToString("HH:mm", CultureInfo.InvariantCulture);
        CurrentTimeTop = localNow.TimeOfDay.TotalMinutes / 60d * HourHeight;
    }

    private static void AssignTimelineLanes(IReadOnlyList<CalendarTimelineItemViewModel> items)
    {
        var laneEnds = new List<double>();
        var component = new List<CalendarTimelineItemViewModel>();
        var componentEnd = double.MinValue;
        foreach (var item in items)
        {
            if (component.Count > 0 && item.TimelineTop >= componentEnd)
            {
                CompleteComponent(component, laneEnds.Count);
                component.Clear();
                laneEnds.Clear();
                componentEnd = double.MinValue;
            }
            var lane = laneEnds.FindIndex(end => end <= item.TimelineTop);
            if (lane < 0) { lane = laneEnds.Count; laneEnds.Add(0d); }
            item.TimelineLane = lane;
            laneEnds[lane] = item.TimelineEnd;
            componentEnd = Math.Max(componentEnd, item.TimelineEnd);
            component.Add(item);
        }
        CompleteComponent(component, laneEnds.Count);
    }

    private static void CompleteComponent(IEnumerable<CalendarTimelineItemViewModel> items, int laneCount)
    {
        foreach (var item in items) item.TimelineLaneCount = Math.Max(1, laneCount);
    }
}

public sealed record CalendarAttendeeKind(bool IsUser, string Label);
public sealed class CalendarAttendeeEditorRow : ViewModelBase
{
    private string _role;
    private string _responseStatus;
    private DateTimeOffset? _respondedAtUtc;
    private readonly string _initialResponseStatus;
    private readonly DateTimeOffset? _initialRespondedAtUtc;

    public CalendarAttendeeEditorRow(DesktopCalendarAttendee attendee)
    {
        Id = attendee.Id; IsUser = attendee.IsUser; _role = attendee.Role; _responseStatus = attendee.ResponseStatus;
        _respondedAtUtc = attendee.RespondedAtUtc; _initialResponseStatus = attendee.ResponseStatus; _initialRespondedAtUtc = attendee.RespondedAtUtc;
    }
    private string? _displayName;
    public string DisplayName => _displayName ?? (IsUser ? "Сотрудник (имя недоступно)" : "Контрагент");
    internal void SetName(string? name) { _displayName = name; OnPropertyChanged(nameof(DisplayName)); }
    public Guid Id { get; }
    public bool IsUser { get; }
    public string KindText => IsUser ? "Сотрудник" : "Контрагент";
    public string Role { get => _role; set => SetProperty(ref _role, value); }
    public string ResponseStatus
    {
        get => _responseStatus;
        set
        {
            if (!SetProperty(ref _responseStatus, value)) return;
            _respondedAtUtc = value == _initialResponseStatus ? _initialRespondedAtUtc : DateTimeOffset.UtcNow;
            OnPropertyChanged(nameof(RespondedAtUtc));
        }
    }
    public DateTimeOffset? RespondedAtUtc => _respondedAtUtc;
    public DesktopCalendarAttendee ToAttendee() => new(Id, IsUser, Role, ResponseStatus, RespondedAtUtc);
}

public sealed partial class CalendarEventEditorViewModel : ViewModelBase
{
    private string _title = string.Empty;
    private string? _description;
    private DateTime? _date = DateTime.Today;
    private DateTime? _endDate = DateTime.Today;
    private bool _isAllDay;
    private string _startTime = "09:00";
    private string _endTime = "10:00";
    private string? _validationMessage;
    private string _attendeeId = string.Empty;
    private bool _isUserAttendee = true;
    private readonly TimeZoneInfo _eventTimeZone;
    private string _projectId = string.Empty;
    private string _status = "scheduled";
    private bool _hasConflict;
    private bool _isSaving;
    public RepeatEditor Repeat { get; } = new();
    private readonly Guid _repeatRequest = Guid.NewGuid();
    public CalendarEventEditorViewModel(DesktopCalendarEvent? source, TimeZoneInfo? localTimeZone = null, bool personal = false)
    {
        IsPersonal = personal;
        Source = source;
        _eventTimeZone = source is null
            ? localTimeZone ?? TimeZoneInfo.Local
            : FindTimeZone(source.TimeZoneId, localTimeZone ?? TimeZoneInfo.Local);
        Attendees = new(source?.Attendees.Select(a => new CalendarAttendeeEditorRow(a)) ?? []);
        AddAttendeeCommand = new AsyncCommand((_, token) => AddAttendeeAsync(token), _ => CanAddAttendee);
        RemoveAttendeeCommand = new AsyncCommand((parameter, _) => { if (parameter is CalendarAttendeeEditorRow row) Attendees.Remove(row); return global::System.Threading.Tasks.Task.CompletedTask; }, _ => CanEditAttendees);
        Repeat.SetDate(source?.EventDate ?? (_date.HasValue ? DateOnly.FromDateTime(_date.Value) : null));
        Repeat.Load(source?.Repeat?.Pattern);
        if (source is null) return;
        _title = source.Title; _description = source.Description; _date = source.EventDate.ToDateTime(TimeOnly.MinValue); _endDate = _date;
        _projectId = source.ProjectId?.ToString() ?? string.Empty; _status = source.Status;
        _isAllDay = source.IsAllDay;
        if (source.StartAtUtc.HasValue) _startTime = TimeZoneInfo.ConvertTime(source.StartAtUtc.Value, _eventTimeZone!).ToString("HH:mm");
        if (source.EndAtUtc.HasValue)
        {
            var endLocal = TimeZoneInfo.ConvertTime(source.EndAtUtc.Value, _eventTimeZone!);
            _endTime = endLocal.ToString("HH:mm"); _endDate = endLocal.Date;
        }
    }
    public DesktopCalendarEvent? Source { get; private set; }
    public bool IsPersonal { get; }
    public bool AllowAttendees => !IsPersonal;
    public IReadOnlyList<CalendarProjectChoice> ProjectChoices { get; set; } = [];
    public CalendarProjectChoice? SelectedProject
    {
        get => ProjectChoices.FirstOrDefault(p => p.Id == (Guid.TryParse(ProjectId, out var id) ? id : (Guid?)null));
        set { ProjectId = value?.Id?.ToString("D") ?? ""; OnPropertyChanged(); }
    }
    public bool IsNew => Source is null;
    public string EditorTitle => IsNew ? "Новое событие" : "Редактор события";
    public string VersionText => IsNew ? TimeZoneText : $"Версия {Source!.Version} · {TimeZoneText}";
    public string TimeZoneText
    {
        get
        {
            var day = DateOnly.FromDateTime(Date ?? TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, _eventTimeZone).Date);
            var time = !IsAllDay && TimeOnly.TryParseExact(StartTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                ? start : new TimeOnly(12, 0);
            return CalendarViewModel.FormatUtcOffset(_eventTimeZone, day, time);
        }
    }
    private void NotifyTimeZoneText()
    {
        OnPropertyChanged(nameof(TimeZoneText));
        OnPropertyChanged(nameof(VersionText));
    }
    public string Title { get => _title; set { if (SetProperty(ref _title, value)) ValidationMessage = null; } }
    public string? Description { get => _description; set => SetProperty(ref _description, value); }
    public DateTime? Date
    {
        get => _date;
        set
        {
            var previous = _date;
            if (!SetProperty(ref _date, value)) return;
            Repeat.SetDate(value.HasValue ? DateOnly.FromDateTime(value.Value) : null);
            if (value.HasValue) EndDate = previous.HasValue && EndDate.HasValue ? value.Value.AddDays((EndDate.Value.Date - previous.Value.Date).Days) : value;
            ValidationMessage = null;
            NotifyTimeZoneText();
        }
    }
    public DateTime? EndDate { get => _endDate; set { if (SetProperty(ref _endDate, value)) ValidationMessage = null; } }
    public bool IsAllDay { get => _isAllDay; set { if (SetProperty(ref _isAllDay, value)) { ValidationMessage = null; NotifyTimeZoneText(); } } }
    public string StartTime { get => _startTime; set { if (SetProperty(ref _startTime, value)) { ValidationMessage = null; NotifyTimeZoneText(); } } }
    public string EndTime { get => _endTime; set { if (SetProperty(ref _endTime, value)) ValidationMessage = null; } }
    public string? ValidationMessage { get => _validationMessage; set => SetProperty(ref _validationMessage, value); }
    public string ProjectId { get => _projectId; set { if (SetProperty(ref _projectId, value)) ValidationMessage = null; } }
    public string Status { get => _status; set { if (SetProperty(ref _status, value)) ValidationMessage = null; } }
    public bool HasConflict { get => _hasConflict; private set => SetProperty(ref _hasConflict, value); }
    public bool IsSaving { get => _isSaving; internal set { if (SetProperty(ref _isSaving, value)) NotifyAttendeeCommands(); } }
    public string ValidationTitle => HasConflict ? "Конфликт версий" : "Проверьте данные";
    public IReadOnlyList<CalendarEventStatusOption> StatusOptions { get; } =
        [new("scheduled", "Запланировано"), new("cancelled", "Отменено")];
    public ObservableCollection<CalendarAttendeeEditorRow> Attendees { get; }
    public string AttendeeId { get => _attendeeId; set { if (SetProperty(ref _attendeeId, value)) { ValidationMessage = null; AddAttendeeCommand.RaiseCanExecuteChanged(); } } }
    public bool IsUserAttendee { get => _isUserAttendee; set { if (SetProperty(ref _isUserAttendee, value)) ResetAttendeeEntry(); } }
    public IReadOnlyList<CalendarAttendeeKind> AttendeeKinds { get; } = [new(true, "Сотрудник"), new(false, "Контрагент")];
    public bool CanAddAttendee => CanEditAttendees && AttendeeAccountId is not null
        && (!ShowEmployeePicker || AttendeePicker?.State == EmployeePickerState.Ready)
        && Attendees.Count(a => a.IsUser == IsUserAttendee) < 500;
    public AsyncCommand AddAttendeeCommand { get; }
    public AsyncCommand RemoveAttendeeCommand { get; }
    public AsyncCommand? SaveCommand { get; private set; }
    public AsyncCommand? CancelCommand { get; private set; }

    internal void AttachCommands(AsyncCommand saveCommand, AsyncCommand cancelCommand)
    {
        SaveCommand = saveCommand;
        CancelCommand = cancelCommand;
        AddAttendeeCommand.CanExecuteChanged += (_, _) => saveCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(SaveCommand));
        OnPropertyChanged(nameof(CancelCommand));
    }

    public bool TryBuild(TimeZoneInfo timeZone, out DesktopCalendarEventCommand command)
    {
        command = null!;
        if (string.IsNullOrWhiteSpace(Title) || Title.Trim().Length > 500 || !Date.HasValue)
        { ValidationMessage = "Укажите название до 500 символов и дату."; return false; }
        var eventDate = DateOnly.FromDateTime(Date.Value);
        var endDate = IsAllDay ? eventDate : DateOnly.FromDateTime((EndDate ?? Date).Value);
        var effectiveTimeZone = _eventTimeZone;
        Guid? projectId = null;
        if (!string.IsNullOrWhiteSpace(ProjectId))
        {
            if (!Guid.TryParse(ProjectId.Trim(), out var parsedProjectId) || parsedProjectId == Guid.Empty)
            { ValidationMessage = "Укажите корректный идентификатор проекта или оставьте поле пустым."; return false; }
            projectId = parsedProjectId;
        }
        if (endDate < eventDate) { ValidationMessage = "Дата окончания не может быть раньше даты начала."; return false; }
        DateTimeOffset? start = null, end = null;
        if (!IsAllDay)
        {
            if (!TimeOnly.TryParseExact(StartTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startTime)
                || !TimeOnly.TryParseExact(EndTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endTime)
                || (endDate == eventDate && endTime <= startTime))
            { ValidationMessage = "Введите время в формате ЧЧ:ММ; окончание должно быть позже начала."; return false; }
            var startLocal = DateTime.SpecifyKind(eventDate.ToDateTime(startTime), DateTimeKind.Unspecified);
            var endLocal = DateTime.SpecifyKind(endDate.ToDateTime(endTime), DateTimeKind.Unspecified);
            if (effectiveTimeZone.IsInvalidTime(startLocal) || effectiveTimeZone.IsInvalidTime(endLocal))
            { ValidationMessage = "Это время отсутствует из-за перехода часового пояса."; return false; }
            start = IsPersonal ? Personal.PersonalTimePolicy.ToUtc(startLocal, effectiveTimeZone)
                : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(startLocal, effectiveTimeZone), TimeSpan.Zero);
            end = IsPersonal ? Personal.PersonalTimePolicy.ToUtc(endLocal, effectiveTimeZone)
                : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(endLocal, effectiveTimeZone), TimeSpan.Zero);
            // Preserve explicit instants when only non-temporal fields are edited.
            if (Source?.StartAtUtc is { } originalStart && TimeZoneInfo.ConvertTime(originalStart, effectiveTimeZone).DateTime == startLocal)
                start = originalStart;
            if (Source?.EndAtUtc is { } originalEnd && TimeZoneInfo.ConvertTime(originalEnd, effectiveTimeZone).DateTime == endLocal)
                end = originalEnd;
        }
        Task.Application.Calendar.EventRepeat? repeat;
        try
        {
            var pattern = Repeat.Build();
            repeat = Source?.Repeat is { } existing ? existing with { Pattern = pattern } : pattern == null ? null : new(pattern, RequestId: _repeatRequest);
        }
        catch (ArgumentException e) { ValidationMessage = e.Message; return false; }
        command = new(projectId, Title.Trim(), string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
            eventDate, IsAllDay, start, end, effectiveTimeZone.Id, Status, Attendees.Select(a => a.ToAttendee()).ToArray(), endDate, repeat);
        return true;
    }

    public void RebaseSource(DesktopCalendarEvent source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Source?.Id != source.Id) throw new ArgumentException("The server event must match the edited event.", nameof(source));
        Source = source;
        HasConflict = true;
        OnPropertyChanged(nameof(Source));
        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(ValidationTitle));
    }

    private static TimeZoneInfo FindTimeZone(string id, TimeZoneInfo fallback)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return fallback; }
        catch (InvalidTimeZoneException) { return fallback; }
    }
}

public sealed partial class CalendarViewModel : ViewModelBase, IDisposable
{
    private readonly Infrastructure.ClosePendingOperations _closeOperations = new();
    internal bool HasUnconfirmedMutation => _closeOperations.HasPending || _pendingCompletions.Count > 0;

    private const double TimelineHourHeight = 69d;
    private readonly IDesktopCalendarApiClient _client;
    private readonly Task.Desktop.Administration.IDesktopEmployeeDirectory? _employeeDirectory;
    private readonly TimeZoneInfo _timeZone;
    private readonly Func<DateTimeOffset> _clock;
    private readonly HashSet<string> _capabilities;
    private CancellationTokenSource? _requestCancellation;
    private long _generation;
    private bool _active;
    private bool _sessionAllowsWrites = true;
    private bool _networkAvailable = true;
    private bool _disposed;
    private bool _saving;
    private CalendarScreenState _state = CalendarScreenState.Inactive;
    private DateOnly _weekStart;
    private DateOnly _selectedDate;
    private DateTime? _eventCreationDate;
    private CalendarViewMode _viewMode = CalendarViewMode.Week;
    private Infrastructure.ViewStateStore? _viewPreferences;

    private IReadOnlyList<CalendarDayViewModel> _days = Array.Empty<CalendarDayViewModel>();
    private CalendarItemViewModel? _selectedItem;
    private DesktopCalendarEvent? _selectedEvent;
    private string? _message;
    private string? _announcement;
    private DateTimeOffset? _lastRefresh;
    private CalendarEventEditorViewModel? _editor;
    private string? _rollbackMessage;

    private readonly Func<DayOfWeek>? _firstDay;
    private readonly Func<TimeOnly>? _workdayStart;
    private DayOfWeek FirstDay => _firstDay?.Invoke() ?? (_freeTimeSettings is { } settings ? (DayOfWeek)(settings.FirstDayOfWeek % 7) : DayOfWeek.Monday);
    public CalendarViewModel(IDesktopCalendarApiClient client, IEnumerable<string>? capabilities = null, TimeZoneInfo? timeZone = null, DateTime? today = null, RecurrencePaneViewModel? recurrence = null, Func<DateTimeOffset>? clock = null, bool personal = false, Func<IReadOnlyList<CalendarProjectChoice>>? projects = null, Func<DayOfWeek>? firstDay = null, Func<TimeOnly>? workdayStart = null, Func<CancellationToken, System.Threading.Tasks.Task<Task.Desktop.Work.DesktopWorkResult<Task.Desktop.Work.DesktopUserSettings>>>? userSettings = null, Task.Desktop.Administration.IDesktopEmployeeDirectory? employeeDirectory = null)
    {
        _firstDay = firstDay; _workdayStart = workdayStart; _employeeDirectory = employeeDirectory;
        IsPersonal = personal; _projects = projects;
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _timeZone = timeZone ?? TimeZoneInfo.Local;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _capabilities = new(capabilities ?? [], StringComparer.Ordinal);
        Recurrence = recurrence;
        if (Recurrence is not null)
        {
            Recurrence.Changed += OnRecurrenceChanged;
            Recurrence.AccessLost += OnRecurrenceAccessLost;
        }
        _selectedDate = DateOnly.FromDateTime(today ?? DateTime.Today);
        _weekStart = StartOfWeek(_selectedDate, FirstDay);
        RefreshCommand = new AsyncCommand((_, token) => LoadAsync(true, token), _ => IsActive && CanRead && !IsBusy);
        PreviousWeekCommand = new AsyncCommand((_, token) => MoveAsync(-1, token), _ => IsActive && CanRead && !IsBusy);
        NextWeekCommand = new AsyncCommand((_, token) => MoveAsync(1, token), _ => IsActive && CanRead && !IsBusy);
        TodayCommand = new AsyncCommand((_, token) => GoTodayAsync(token), _ => IsActive && CanRead && !IsBusy);
        DayModeCommand = new AsyncCommand((_, token) => SetViewModeAsync(CalendarViewMode.Day, token), _ => IsActive && CanRead && !IsBusy && ViewMode != CalendarViewMode.Day);
        WeekModeCommand = new AsyncCommand((_, token) => SetViewModeAsync(CalendarViewMode.Week, token), _ => IsActive && CanRead && !IsBusy && ViewMode != CalendarViewMode.Week);
        MonthModeCommand = new AsyncCommand((_, token) => SetViewModeAsync(CalendarViewMode.Month, token), _ => IsActive && CanRead && !IsBusy && ViewMode != CalendarViewMode.Month);
        SelectItemCommand = new AsyncCommand((parameter, _) =>
        {
            if (parameter is CalendarItemViewModel item) SelectedItem = item;
            return global::System.Threading.Tasks.Task.CompletedTask;
        }, parameter => IsActive && parameter is CalendarItemViewModel);
        RecordThoughtCommand = new AsyncCommand(async (parameter, token) =>
        {
            var date = parameter switch
            {
                CalendarDayViewModel day => day.Date,
                CalendarAgendaDay agenda => agenda.Day.Date,
                DateOnly selected => selected,
                _ => _selectedDate,
            };
            if (RecordThoughtAtDate is { } open) await open(date, token);
        }, parameter => parameter is CalendarDayViewModel or CalendarAgendaDay or DateOnly && IsActive && CanRead && !IsReadOnly && !IsBusy &&
            Editor is null && Recurrence?.IsOpen != true && RecordThoughtAtDate is not null && CanRecordThought?.Invoke() == true);
        NewEventCommand = new AsyncCommand((parameter, _) => { Editor = CreateEditor(null, parameter as CalendarDraftPosition); return global::System.Threading.Tasks.Task.CompletedTask; },
            parameter => CanCreate && Editor is null && parameter is not CalendarDraftPosition { MonthOnly: true });
        EditEventCommand = new AsyncCommand((_, _) => { if (SelectedEvent is not null) Editor = CreateEditor(SelectedEvent); return global::System.Threading.Tasks.Task.CompletedTask; }, _ => CanEdit);
        SaveEventCommand = new AsyncCommand((_, token) => SaveAsync(token), _ => CanSave);
        CancelEditorCommand = new AsyncCommand((_, _) => { Editor = null; return global::System.Threading.Tasks.Task.CompletedTask; }, _ => Editor is not null && !IsBusy);
        InitializeAgenda();
        InitializeFreeTime(userSettings);
    }

    public IReadOnlyList<CalendarDayViewModel> Days
    {
        get => _days;
        private set
        {
            if (!SetProperty(ref _days, value)) return;
            OnPropertyChanged(nameof(MonthWeeks));
            OnPropertyChanged(nameof(MonthWeekdays));
            OnPropertyChanged(nameof(CorporateTimelineHeight));
            RebuildAgenda();
        }
    }

    public IEnumerable<CalendarDayViewModel[]> MonthWeeks => Days.Chunk(7);
    public IEnumerable<CalendarDayViewModel> MonthWeekdays => Days.Take(7);
    public double CorporateTimelineHeight => Math.Max(TimelineCanvasHeight, Days.SelectMany(day => day.TimelineItems)
        .Select(item => item.TimelineEnd).DefaultIfEmpty(0).Max());
    public IReadOnlyList<CalendarHourMarker> HourMarkers { get; } = Enumerable.Range(0, 24).Select(hour => new CalendarHourMarker($"{hour:00}:00", hour * TimelineHourHeight)).ToArray();
    public double TimelineCanvasHeight => 24d * TimelineHourHeight;
    public double InitialTimelineOffset => (_workdayStart?.Invoke().ToTimeSpan().TotalHours ?? 8d) * TimelineHourHeight;
    public string TimeZoneText => _timeZone.Id;
    public string TimeZoneLabel => IsPersonal ? "Местное время" : TimeZoneText;
    public void RefreshCurrentTime()
    {
        var now = _clock();
        foreach (var day in Days) day.UpdateCurrentTime(now);
    }
    public RecurrencePaneViewModel? Recurrence { get; }
    private void OnRecurrenceChanged() { if (_active && CanRead) _ = LoadAsync(true, CancellationToken.None); }
    private void OnRecurrenceAccessLost() { Message = "Доступ к сериям отозван или сессия завершена. Обновите календарь."; }
    public DateOnly WeekStart => _weekStart;
    public CalendarViewMode ViewMode { get => _viewMode; private set { if (SetProperty(ref _viewMode, value)) { OnPropertyChanged(nameof(WeekRangeText)); OnPropertyChanged(nameof(CorporatePeriodText)); OnPropertyChanged(nameof(CalendarColumns)); OnPropertyChanged(nameof(DayCellHeight)); OnPropertyChanged(nameof(IsTimelineMode)); OnPropertyChanged(nameof(IsMonthMode)); RaiseCommands(); } } }
    public int CalendarColumns => ViewMode == CalendarViewMode.Day ? 1 : 7;
    public double DayCellHeight => ViewMode == CalendarViewMode.Month ? 150 : 470;
    public bool IsTimelineMode => ViewMode is CalendarViewMode.Day or CalendarViewMode.Week;
    public bool IsMonthMode => ViewMode == CalendarViewMode.Month;
    public DateTime? SelectedDate
    {
        get => _selectedDate.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (_saving) return;
            if (!value.HasValue) { ClearCreationDay(); return; }
            var date = DateOnly.FromDateTime(value.Value);
            _eventCreationDate = date.ToDateTime(TimeOnly.MinValue);
            if (date == _selectedDate) return;
            CloseFreeTime();
            SetDateAnchor(date);
            ClearSelection();
            if (_active && CanRead) _ = LoadAsync(false, CancellationToken.None);
        }
    }
    internal void SelectVisibleDate(CalendarDayViewModel day)
    {
        if (!_active || !CanRead || IsBusy || !Days.Contains(day)) return;
        _eventCreationDate = day.Date.ToDateTime(TimeOnly.MinValue);
        if (day.Date == _selectedDate) return;
        if (ViewMode == CalendarViewMode.Month && !day.IsCurrentMonth)
        {
            SelectedDate = day.Date.ToDateTime(TimeOnly.MinValue);
            return;
        }

        // The visible period is already loaded. Keep the date control and its keyboard focus alive.
        CloseFreeTime();
        SetDateAnchor(day.Date);
        ClearSelection();
        foreach (var visibleDay in Days)
            visibleDay.IsSelectedDate = ReferenceEquals(visibleDay, day);
    }

    private void SetDateAnchor(DateOnly date)
    {
        _selectedDate = date;
        _weekStart = StartOfWeek(date, FirstDay);
        OnPropertyChanged(nameof(SelectedDate));
        OnPropertyChanged(nameof(WeekStart));
        OnPropertyChanged(nameof(WeekRangeText));
        OnPropertyChanged(nameof(CorporatePeriodText));
        OnPropertyChanged(nameof(SelectedDateUtcOffsetText));
        OnPropertyChanged(nameof(AgendaPosition));
    }

    public string WeekRangeText => ViewMode switch
    {
        CalendarViewMode.Day => _selectedDate.ToDateTime(TimeOnly.MinValue).ToString("dddd, d MMMM yyyy", CultureInfo.GetCultureInfo("ru-RU")),
        CalendarViewMode.Month => _selectedDate.ToDateTime(TimeOnly.MinValue).ToString("MMMM yyyy", CultureInfo.GetCultureInfo("ru-RU")),
        _ => string.Create(CultureInfo.GetCultureInfo("ru-RU"), $"{_weekStart.ToDateTime(TimeOnly.MinValue):d MMM} — {_weekStart.AddDays(6).ToDateTime(TimeOnly.MinValue):d MMM yyyy}"),
    };
    public string CorporatePeriodText
    {
        get
        {
            var culture = CultureInfo.GetCultureInfo("ru-RU");
            var title = WeekRangeText;
            if (ViewMode == CalendarViewMode.Week && _weekStart.Month == _weekStart.AddDays(6).Month)
                title = string.Create(culture, $"{_weekStart.Day}–{_weekStart.AddDays(6):d MMMM yyyy}");
            return char.ToUpper(title[0], culture) + title[1..];
        }
    }

    public string SelectedDateUtcOffsetText => FormatUtcOffset(_timeZone, _selectedDate, new TimeOnly(12, 0));

    internal static string FormatUtcOffset(TimeZoneInfo zone, DateOnly date, TimeOnly time)
    {
        var offset = zone.GetUtcOffset(date.ToDateTime(time));
        return $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset.Duration():hh\\:mm}";
    }

    public CalendarScreenState State { get => _state; private set { if (SetProperty(ref _state, value)) { OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(IsSaving)); OnPropertyChanged(nameof(ShowMessage)); OnPropertyChanged(nameof(ShowInitialLoading)); OnPropertyChanged(nameof(ShowEmptyState)); OnPropertyChanged(nameof(ShowStateBanner)); OnPropertyChanged(nameof(StateTitle)); OnPropertyChanged(nameof(StateDescription)); RaiseCommands(); } } }
    public bool IsActive => _active;
    public bool IsBusy => IsFindingTime || _saving || State is CalendarScreenState.Loading or CalendarScreenState.Refreshing;
    public bool IsSaving => _saving;
    public bool ShowInitialLoading => State == CalendarScreenState.Loading && Days.Count == 0;
    public bool ShowEmptyState => State == CalendarScreenState.Empty && ChosenFreeTime is null;
    public bool IsReadOnly => !_networkAvailable || !_sessionAllowsWrites
        || !(_capabilities.Contains("CalendarEvent.Create") || _capabilities.Contains("CalendarEvent.Update"));
    public bool ShowReadOnlyState => _active && CanRead && IsReadOnly;
    public bool ShowStateBanner => State is CalendarScreenState.Error or CalendarScreenState.Forbidden or CalendarScreenState.SessionEnded;
    public string StateTitle => State switch
    {
        CalendarScreenState.Forbidden => "Календарь недоступен",
        CalendarScreenState.SessionEnded => "Сессия завершена",
        _ => "Не удалось обновить календарь",
    };
    public string StateDescription => Message ?? "Повторите обновление.";
    public bool ShowMessage => State is CalendarScreenState.Loading or CalendarScreenState.Error or CalendarScreenState.Forbidden or CalendarScreenState.SessionEnded || Message is not null;
    public string? Message { get => _message; private set { if (SetProperty(ref _message, value)) { OnPropertyChanged(nameof(ShowMessage)); OnPropertyChanged(nameof(StateDescription)); } } }
    public string? Announcement { get => _announcement; private set => SetProperty(ref _announcement, value); }
    public string LastSuccessfulRefreshText => _lastRefresh.HasValue ? $"Обновлено {_lastRefresh.Value.ToLocalTime():HH:mm}" : "Ещё не обновлялось";
    public bool CanRead => _capabilities.Contains("Calendar.Read");
    public bool IsPersonal { get; }
    private readonly Func<IReadOnlyList<CalendarProjectChoice>>? _projects;
    public bool CanCreate => CanRead && _active && _sessionAllowsWrites && _networkAvailable && _capabilities.Contains("CalendarEvent.Create") && Editor is null;
    public bool CanEdit => CanRead && _active && _sessionAllowsWrites && _networkAvailable && _capabilities.Contains("CalendarEvent.Update") && SelectedEvent is not null && Editor is null;
    public bool CanTrashEvents => CanRead && _active && _sessionAllowsWrites && _networkAvailable && _capabilities.Contains("CalendarEvent.Delete") && Editor is null;
    public bool CanTrash => CanTrashEvents && SelectedEvent is not null;
    public bool CanSave => CanRead && _active && _sessionAllowsWrites && _networkAvailable && Editor is not null && !IsBusy && !Editor.AddAttendeeCommand.IsExecuting
        && (Editor.Source is null ? _capabilities.Contains("CalendarEvent.Create") : _capabilities.Contains("CalendarEvent.Update"));
    public string WriteAccessText => IsPersonal ? "Календарь сохраняется на этом компьютере. Пересечения показываются как предупреждения. При повторе часов используется первый UTC-момент."
        : !_networkAvailable
        ? "Сервер недоступен. Подтверждённый календарь доступен только для просмотра."
        : CanCreate || _capabilities.Contains("CalendarEvent.Update") ? "Изменения календаря синхронизируются с сервером компании." : "Календарь доступен только для просмотра.";
    public CalendarItemViewModel? SelectedItem { get => _selectedItem; set { if (SetProperty(ref _selectedItem, value)) { UpdateSelectionFlags(); OnPropertyChanged(nameof(HasSelectedItem)); _ = LoadSelectedEventAsync(value); } } }
    public bool HasSelectedItem => SelectedItem is not null;
    public DesktopCalendarEvent? SelectedEvent { get => _selectedEvent; private set { if (SetProperty(ref _selectedEvent, value)) { OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanTrash)); OnPropertyChanged(nameof(CanTrashEvents)); RaiseCommands(); } } }
    public CalendarEventEditorViewModel? Editor { get => _editor; private set { if (!ReferenceEquals(_editor, value)) { _editor?.Dispose(); SetProperty(ref _editor, value); OnPropertyChanged(nameof(CanCreate)); OnPropertyChanged(nameof(CanEdit)); RaiseCommands(); } } }
    public string? RollbackMessage { get => _rollbackMessage; private set { if (SetProperty(ref _rollbackMessage, value)) OnPropertyChanged(nameof(ShowRollback)); } }
    public bool ShowRollback => RollbackMessage is not null;
    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand PreviousWeekCommand { get; }
    public AsyncCommand NextWeekCommand { get; }
    public AsyncCommand TodayCommand { get; }
    public AsyncCommand DayModeCommand { get; }
    public AsyncCommand WeekModeCommand { get; }
    public AsyncCommand MonthModeCommand { get; }
    public AsyncCommand SelectItemCommand { get; }
    /// <summary>Shell routing for an unsaved note whose planning day came from the calendar.</summary>
    public Func<DateOnly, CancellationToken, global::System.Threading.Tasks.Task>? RecordThoughtAtDate { get; set; }
    internal Func<bool>? CanRecordThought { get; set; }
    public AsyncCommand RecordThoughtCommand { get; }
    public AsyncCommand NewEventCommand { get; }
    public AsyncCommand EditEventCommand { get; }
    public AsyncCommand SaveEventCommand { get; }
    public AsyncCommand CancelEditorCommand { get; }

    public async global::System.Threading.Tasks.Task<DesktopCalendarTrashReceipt?> TrashSelectedEventAsync(CancellationToken cancellationToken, CalendarItemViewModel? row = null)
    {
        var source = SelectedEvent;
        if (!CanTrashEvents || row is { IsCalendarEvent: false }) return null;
        if (row != null && source?.Id != row.Id)
        {
            DesktopCalendarResult<DesktopCalendarEvent> read;
            try { read = await _client.GetEventAsync(row.Id, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return null; }
            catch { Message = "Не удалось подтвердить событие. Оно осталось в календаре."; return null; }
            if (!CanTrashEvents || read is not DesktopCalendarResult<DesktopCalendarEvent>.Succeeded confirmed || confirmed.Value.Id != row.Id)
            { Message = "Не удалось подтвердить событие. Обновите календарь."; return null; }
            source = confirmed.Value;
        }
        if (source == null) return null;
        DesktopCalendarResult<DesktopCalendarTrashReceipt> result;
        var repeat = source.Repeat;
        if (repeat != null)
        {
            var scope = Views.SeriesScope.Ask("Удалить событие");
            if (scope == null) return null;
            repeat = repeat with { Scope = scope.Value };
        }
        try
        {
            result = await _closeOperations.TrackAsync(() => repeat == null
            ? _client.TrashEventAsync(source.Id, source.Version, cancellationToken)
            : _client.TrashSeriesAsync(source.Id, source.Version, repeat, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return null; }
        catch { Message = "Не удалось удалить событие. Оно осталось в календаре."; return null; }
        if (result is DesktopCalendarResult<DesktopCalendarTrashReceipt>.Succeeded success)
        {
            await Controls.QuickDeleteButton.AnimateConfirmedRemovalAsync();
            if (SelectedEvent?.Id == source.Id) ClearSelection();
            await LoadAsync(true, cancellationToken);
            Announcement = $"Событие «{source.Title}» удалено.";
            return success.Value;
        }
        Message = result switch
        {
            DesktopCalendarResult<DesktopCalendarTrashReceipt>.VersionConflict => "Событие изменено другим пользователем и осталось в календаре.",
            DesktopCalendarResult<DesktopCalendarTrashReceipt>.NotFound => "Событие уже удалено или недоступно.",
            DesktopCalendarResult<DesktopCalendarTrashReceipt>.Forbidden => "Нет права удалить событие.",
            DesktopCalendarResult<DesktopCalendarTrashReceipt>.AuthenticationFailure => "Сессия завершена. Событие осталось в календаре.",
            DesktopCalendarResult<DesktopCalendarTrashReceipt>.ValidationFailure validation => validation.Message,
            _ => "Не удалось удалить событие. Оно осталось в календаре.",
        };
        Announcement = Message;
        return null;
    }

    public async global::System.Threading.Tasks.Task<bool> RestoreTrashedEventAsync(DesktopCalendarTrashReceipt receipt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        DesktopCalendarResult<DesktopCalendarEvent> result;
        try { result = await _closeOperations.TrackAsync(() => _client.RestoreTrashedEventAsync(receipt.Id, receipt.Version, cancellationToken)); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return false; }
        catch { Message = "Не удалось восстановить событие. Оно остаётся в корзине."; return false; }
        if (result is not DesktopCalendarResult<DesktopCalendarEvent>.Succeeded success)
        {
            Message = result switch
            {
                DesktopCalendarResult<DesktopCalendarEvent>.VersionConflict => "Событие изменено другим пользователем. Восстановление не выполнено.",
                DesktopCalendarResult<DesktopCalendarEvent>.Forbidden => "Нет права восстановить событие.",
                DesktopCalendarResult<DesktopCalendarEvent>.AuthenticationFailure => "Сессия завершена. Восстановление не выполнено.",
                DesktopCalendarResult<DesktopCalendarEvent>.ValidationFailure validation => validation.Message,
                _ => "Не удалось восстановить событие. Оно остаётся в корзине.",
            };
            Announcement = Message;
            return false;
        }
        await LoadAsync(true, cancellationToken);
        Announcement = $"Событие «{success.Value.Title}» восстановлено.";
        return true;
    }

    private CalendarEventEditorViewModel CreateEditor(DesktopCalendarEvent? source, CalendarDraftPosition? position = null)
    {
        var editor = new CalendarEventEditorViewModel(source, _timeZone, IsPersonal) { ProjectChoices = _projects?.Invoke() ?? [] };
        if (position is not null)
        {
            editor.Date = position.Date.ToDateTime(TimeOnly.MinValue);
            if (position.Time is { } time)
            {
                editor.IsAllDay = false;
                editor.StartTime = time.ToString("HH:mm", CultureInfo.InvariantCulture);
                editor.EndTime = time.AddMinutes(30, out var days).ToString("HH:mm", CultureInfo.InvariantCulture);
                editor.EndDate = editor.Date.Value.AddDays(days);
            }
        }
        else if (source is null && _eventCreationDate is { } date) editor.Date = date;
        editor.AuthenticationRequired += () => UpdateSessionState(false);
        editor.InitializePeople(_employeeDirectory, _capabilities, _active && CanRead && _sessionAllowsWrites && _networkAvailable
            && (source is null ? _capabilities.Contains("CalendarEvent.Create") : _capabilities.Contains("CalendarEvent.Update")));
        editor.AttachCommands(SaveEventCommand, CancelEditorCommand);
        return editor;
    }

    internal void RestoreViewPreference(Infrastructure.ViewStateStore store)
    {
        _viewPreferences = store;
        if (store.CalendarMode is { } mode) ViewMode = mode;
    }

    internal void ClearCreationDay() => _eventCreationDate = null;

    public void Activate()
    {
        if (_disposed || _active) return;
        _active = true; UpdateEditorAccess(); Recurrence?.SetAccess(_capabilities, _sessionAllowsWrites); OnPropertyChanged(nameof(IsActive)); OnPropertyChanged(nameof(CanCreate)); OnPropertyChanged(nameof(ShowReadOnlyState)); RaiseCommands();
        if (!CanRead) { ClearProtectedData(); State = CalendarScreenState.Forbidden; Message = "Нет права Calendar.Read для просмотра расписания."; return; }
        if (!_networkAvailable)
        {
            State = Days.Count > 0 ? CalendarScreenState.Loaded : CalendarScreenState.Error;
            Message = Days.Count > 0 ? null : "Сервер недоступен, а подтверждённый кэш календаря ещё не создан.";
            return;
        }
        _ = LoadAsync(false, CancellationToken.None);
    }

    public async global::System.Threading.Tasks.Task ActivateAsync()
    {
        if (_disposed || _active) return;
        _active = true; UpdateEditorAccess(); Recurrence?.SetAccess(_capabilities, _sessionAllowsWrites); OnPropertyChanged(nameof(IsActive)); OnPropertyChanged(nameof(CanCreate)); OnPropertyChanged(nameof(ShowReadOnlyState)); RaiseCommands();
        if (!CanRead) { ClearProtectedData(); State = CalendarScreenState.Forbidden; Message = "Нет права Calendar.Read для просмотра расписания."; return; }
        if (!_networkAvailable)
        {
            State = Days.Count > 0 ? CalendarScreenState.Loaded : CalendarScreenState.Error;
            Message = Days.Count > 0 ? null : "Сервер недоступен, а подтверждённый кэш календаря ещё не создан.";
            return;
        }
        await LoadAsync(false, CancellationToken.None);
    }

    public void Deactivate()
    {
        _eventCreationDate = null;
        if (!_active) return;
        CloseFreeTime();
        _active = false; UpdateEditorAccess(); Recurrence?.SetAccess(_capabilities, false); Interlocked.Increment(ref _generation); _requestCancellation?.Cancel();
        State = CalendarScreenState.Inactive; OnPropertyChanged(nameof(IsActive)); OnPropertyChanged(nameof(CanCreate)); OnPropertyChanged(nameof(ShowReadOnlyState)); RaiseCommands();
    }

    public async System.Threading.Tasks.Task OpenEventByIdAsync(Guid id)
    {
        if (!_active || !CanRead || !_networkAvailable || _disposed) return;
        if (Editor is not null) { Message = "Сначала сохраните или закройте открытую форму события."; return; }
        var token = _requestCancellation?.Token ?? CancellationToken.None;
        var result = await _client.GetEventAsync(id, token);
        if (token.IsCancellationRequested || !_active || !CanRead || _disposed) return;
        if (result is not DesktopCalendarResult<DesktopCalendarEvent>.Succeeded success)
        {
            ClearSelection(); HandleFailure(result, Days.Count > 0); return;
        }
        var value = success.Value;
        ClearCreationDay();
        SetDateAnchor(value.EventDate);
        var expectedGeneration = _generation + 1;
        await LoadAsync(false, CancellationToken.None);
        if (!_active || !CanRead || _disposed || _generation != expectedGeneration || State is not (CalendarScreenState.Loaded or CalendarScreenState.Empty)) return;
        _selectedItem = Days.SelectMany(d => d.Items).FirstOrDefault(i => i.Id == id)
            ?? new CalendarItemViewModel(new(id, DesktopScheduleItemType.CalendarEvent, value.Title, value.EventDate,
                value.StartAtUtc, value.EndAtUtc, value.IsAllDay, value.ProjectId, value.Status, null), null, _timeZone);
        OnPropertyChanged(nameof(SelectedItem)); OnPropertyChanged(nameof(HasSelectedItem)); UpdateSelectionFlags();
        SelectedEvent = value; Announcement = $"Открыто событие {value.Title}.";
    }

    public void UpdateCapabilities(IEnumerable<string>? capabilities)
    {
        _capabilities.Clear(); foreach (var capability in capabilities ?? []) _capabilities.Add(capability);
        UpdateEditorAccess();
        Recurrence?.SetAccess(_capabilities, _active && _sessionAllowsWrites); OnPropertyChanged(nameof(CanRead)); OnPropertyChanged(nameof(CanCreate)); OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanTrash)); OnPropertyChanged(nameof(CanTrashEvents)); OnPropertyChanged(nameof(WriteAccessText)); RaiseCommands();
        OnPropertyChanged(nameof(IsReadOnly)); OnPropertyChanged(nameof(ShowReadOnlyState));
        if (!IsPersonal && !_capabilities.Contains("Task.Read"))
        {
            ApplyAgendaMonth(null);
            RebuildAgenda();
        }
        if (!CanRead) { Interlocked.Increment(ref _generation); _requestCancellation?.Cancel(); ClearProtectedData(); State = CalendarScreenState.Forbidden; Message = "Право Calendar.Read отозвано. Данные календаря очищены."; }
        else if (_active && State == CalendarScreenState.Forbidden) _ = LoadAsync(false, CancellationToken.None);
    }

    public void UpdateSessionState(bool signedIn)
    {
        _sessionAllowsWrites = signedIn; UpdateEditorAccess(); Recurrence?.SetAccess(_capabilities, _active && signedIn);
        OnPropertyChanged(nameof(CanCreate)); OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanTrash)); OnPropertyChanged(nameof(CanTrashEvents)); RaiseCommands();
        OnPropertyChanged(nameof(IsReadOnly)); OnPropertyChanged(nameof(ShowReadOnlyState));
        if (signedIn) return;
        Interlocked.Increment(ref _generation); _requestCancellation?.Cancel(); ClearProtectedData(preserveEditor: true); State = CalendarScreenState.SessionEnded;
        if (Editor is not null) Editor.ValidationMessage = "Сессия завершена. Черновик сохранён в форме и не будет отправлен автоматически.";
        Message = "Сессия завершена. Подтверждённые данные календаря очищены; открытый черновик сохранён.";
    }

    public void UpdateConnectivity(bool available)
    {
        if (_networkAvailable == available) return;
        _networkAvailable = available; UpdateEditorAccess();
        if (!available && (FreeTimeSlots.Count > 0 || ChosenFreeTime is not null))
        {
            _freeTimeStale = true;
            FreeTimeMessage = "Сервер недоступен. Данные могут быть неактуальны. Создание и сохранение заблокированы.";
            Announcement = FreeTimeMessage;
        }
        Recurrence?.SetAccess(_capabilities, _active && _sessionAllowsWrites && available);
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanTrash)); OnPropertyChanged(nameof(CanTrashEvents));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(WriteAccessText));
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(ShowReadOnlyState));
        if (!available && Editor is not null)
        {
            Editor.ValidationMessage = "Сервер недоступен. Черновик сохранён в форме и не будет отправлен автоматически.";
        }
        RaiseCommands();
    }

    private async global::System.Threading.Tasks.Task MoveAsync(int direction, CancellationToken token)
    {
        CloseFreeTime();
        ClearCreationDay();
        var date = ViewMode switch
        {
            CalendarViewMode.Day => _selectedDate.AddDays(direction),
            CalendarViewMode.Month => _selectedDate.AddMonths(direction),
            _ => _selectedDate.AddDays(7 * direction),
        };
        SetDateAnchor(date);
        ClearSelection();
        await LoadAsync(false, token);
    }

    private async global::System.Threading.Tasks.Task SetViewModeAsync(CalendarViewMode mode, CancellationToken token)
    {
        if (ViewMode == mode) return;
        CloseFreeTime();
        ViewMode = mode;
        _viewPreferences?.SetCalendarMode(mode);
        ClearSelection();
        await LoadAsync(false, token);
    }

    internal async global::System.Threading.Tasks.Task GoTodayAsync(CancellationToken token)
    {
        CloseFreeTime();
        ClearCreationDay();
        SetDateAnchor(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_clock(), _timeZone).DateTime));
        ClearSelection();
        await LoadAsync(false, token);
    }

    private async global::System.Threading.Tasks.Task LoadAsync(bool refresh, CancellationToken token)
    {
        if (!_active || !CanRead || _disposed) return;
        _requestCancellation?.Cancel(); _requestCancellation?.Dispose();
        _requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var generation = Interlocked.Increment(ref _generation); var ct = _requestCancellation.Token;
        if (!refresh)
        {
            ApplyAgendaMonth(null);
            AgendaActionMessage = null;
            Days = [];
        }
        var hadData = Days.Count > 0; State = refresh && hadData ? CalendarScreenState.Refreshing : CalendarScreenState.Loading;
        Message = refresh && hadData ? "Обновляем календарь; подтверждённые данные остаются видимыми." : "Загрузка расписания…";
        try
        {
            var (firstDate, lastDateExclusive) = GetVisibleDateRange(_selectedDate, ViewMode, FirstDay);
            _weekStart = StartOfWeek(_selectedDate, FirstDay);
            OnPropertyChanged(nameof(WeekStart)); OnPropertyChanged(nameof(WeekRangeText)); OnPropertyChanged(nameof(CorporatePeriodText));
            var (fromUtc, toUtc) = GetUtcRange(firstDate, lastDateExclusive, _timeZone);
            var scheduleTask = _client.GetScheduleAsync(fromUtc, toUtc, _timeZone.Id, ct);
            var conflictsTask = _client.GetConflictsAsync(fromUtc, toUtc, ct);
            var monthPlansTask = ReadAgendaMonthAsync(ct);
            await global::System.Threading.Tasks.Task.WhenAll(scheduleTask, conflictsTask, monthPlansTask);
            if (!_active || generation != _generation || ct.IsCancellationRequested) return;
            if (monthPlansTask.Result is Task.Desktop.TaskApi.DesktopTasksApiResult<Task.Desktop.TaskApi.DesktopTaskPage>.AuthenticationFailure)
            {
                UpdateSessionState(false);
                return;
            }
            if (scheduleTask.Result is DesktopCalendarResult<DesktopSchedulePage>.Succeeded schedule
                && conflictsTask.Result is DesktopCalendarResult<IReadOnlyList<DesktopScheduleConflict>>.Succeeded conflicts)
            {
                _freeTimeSearch.Remember(schedule.Value);
                ApplyAgendaMonth(monthPlansTask.Result);
                Apply(schedule.Value, conflicts.Value, firstDate, lastDateExclusive); _lastRefresh = DateTimeOffset.UtcNow; OnPropertyChanged(nameof(LastSuccessfulRefreshText));
                State = schedule.Value.Items.Count == 0 ? CalendarScreenState.Empty : CalendarScreenState.Loaded;
                Message = schedule.Value.Items.Count == 0 ? "В выбранном периоде нет записей." : null;
                Announcement = schedule.Value.Items.Count == 0 ? "В выбранном периоде нет записей." : $"Загружено записей: {schedule.Value.Items.Count}.";
                return;
            }
            if (scheduleTask.Result is not DesktopCalendarResult<DesktopSchedulePage>.Succeeded) HandleFailure(scheduleTask.Result, hadData);
            else HandleFailure(conflictsTask.Result, hadData);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (InvalidTimeZoneException)
        {
            if (generation == _generation && _active)
            {
                State = CalendarScreenState.Error;
                Message = "Не удалось определить корректные границы выбранного периода.";
            }
        }
        catch (ArgumentException)
        {
            if (generation == _generation && _active)
            {
                State = CalendarScreenState.Error;
                Message = "Не удалось определить корректные границы выбранного периода.";
            }
        }
    }

    private void Apply(DesktopSchedulePage page, IReadOnlyList<DesktopScheduleConflict> conflicts, DateOnly firstDate, DateOnly lastDateExclusive)
    {
        foreach (var item in page.Items.Where(item => item.ItemType == DesktopScheduleItemType.Task && item.Status == "completed"))
            _pendingCompletions.Remove(item.ObjectId);
        var byId = conflicts.SelectMany(c => new[] { (c.LeftObjectId, c), (c.RightObjectId, c) }).GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.c.Severity).First().c);
        var items = page.Items.Select(i => new CalendarItemViewModel(i, byId.GetValueOrDefault(i.ObjectId), _timeZone)).ToArray();
        Days = Enumerable.Range(0, lastDateExclusive.DayNumber - firstDate.DayNumber).Select(offset =>
        {
            var date = firstDate.AddDays(offset);
            return new CalendarDayViewModel(date, items.Where(i => i.AppearsOn(date, _timeZone)), date.Month == _selectedDate.Month, _timeZone, _clock())
            {
                IsSelectedDate = date == _selectedDate,
            };
        }).ToArray();
        ClearSelection();
    }

    private void HandleFailure<T>(DesktopCalendarResult<T> result, bool hadData)
    {
        Message = result switch
        {
            DesktopCalendarResult<T>.Forbidden => "Нет права Calendar.Read для просмотра расписания.",
            DesktopCalendarResult<T>.AuthenticationFailure => "Сессия завершена. Войдите снова.",
            DesktopCalendarResult<T>.ValidationFailure v => v.Message,
            DesktopCalendarResult<T>.MalformedResponse => "Сервер вернул некорректное расписание.",
            _ => hadData ? "Не удалось обновить календарь. Показаны последние подтверждённые данные." : "Сервер календаря временно недоступен.",
        };
        State = result is DesktopCalendarResult<T>.Forbidden ? CalendarScreenState.Forbidden
            : result is DesktopCalendarResult<T>.AuthenticationFailure ? CalendarScreenState.SessionEnded
            : CalendarScreenState.Error;
        if (State == CalendarScreenState.SessionEnded)
        {
            _sessionAllowsWrites = false;
            UpdateEditorAccess();
            OnPropertyChanged(nameof(CanCreate)); OnPropertyChanged(nameof(CanEdit)); RaiseCommands();
        }
        if (State == CalendarScreenState.SessionEnded) ClearProtectedData(preserveEditor: true);
        else if (!hadData || State == CalendarScreenState.Forbidden) ClearProtectedData();
        Announcement = Message;
    }

    private async global::System.Threading.Tasks.Task LoadSelectedEventAsync(CalendarItemViewModel? item)
    {
        SelectedEvent = null;
        if (item?.IsCalendarEvent != true || !_active) return;
        var generation = _generation;
        DesktopCalendarResult<DesktopCalendarEvent> result;
        try { result = await _client.GetEventAsync(item.Id, _requestCancellation?.Token ?? CancellationToken.None); }
        catch (OperationCanceledException) { return; }
        catch
        {
            if (_active && generation == _generation && ReferenceEquals(item, SelectedItem)) Message = "Не удалось загрузить детали события.";
            return;
        }
        if (!_active || generation != _generation || !ReferenceEquals(item, SelectedItem)) return;
        if (result is DesktopCalendarResult<DesktopCalendarEvent>.Succeeded success) { SelectedEvent = success.Value; Announcement = $"Открыто событие {success.Value.Title}."; }
        else if (result is DesktopCalendarResult<DesktopCalendarEvent>.Forbidden or DesktopCalendarResult<DesktopCalendarEvent>.AuthenticationFailure) HandleFailure(result, Days.Count > 0);
        else Message = "Не удалось загрузить детали события.";
    }

    internal Action<UsageEvent>? Usage { get; init; }

    private static bool EventChanged(DesktopCalendarEvent before, DesktopCalendarEvent after) =>
        before != (after with { Version = before.Version, UpdatedAtUtc = before.UpdatedAtUtc, EntityTag = before.EntityTag, Attendees = before.Attendees })
        || !before.Attendees.Select(attendee => (attendee.Id, attendee.IsUser, attendee.Role)).ToHashSet()
            .SetEquals(after.Attendees.Select(attendee => (attendee.Id, attendee.IsUser, attendee.Role)));

    private async global::System.Threading.Tasks.Task SaveAsync(CancellationToken token)
    {
        var editor = Editor;
        if (!CanSave || editor is null || !editor.TryBuild(_timeZone, out _)) return;
        RollbackMessage = null;
        var generation = _generation;
        DesktopCalendarResult<DesktopCalendarEvent> result;
        _saving = true; editor.IsSaving = true; OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(IsSaving)); RaiseCommands();
        try
        {
            if (!await editor.ValidateNewEmployeesAsync(token) || !ReferenceEquals(editor, Editor)
                || !_active || !_sessionAllowsWrites || !_networkAvailable || !CanRead || generation != _generation
                || !(editor.Source is null ? _capabilities.Contains("CalendarEvent.Create") : _capabilities.Contains("CalendarEvent.Update"))) return;
            if (!editor.TryBuild(_timeZone, out var command)) return;
            if (editor.Source?.Repeat != null && command.Repeat is { } repeat)
            {
                var scope = Views.SeriesScope.Ask("Изменить событие");
                if (scope == null) return;
                if (scope == Task.Domain.Recurrence.RecurrenceChangeScope.EntireSeries &&
                    editor.Source.Repeat.Pattern is { } original && repeat.Pattern is { } pattern)
                    repeat = repeat with { Pattern = pattern with { Start = original.Start } };
                command = command with { Repeat = repeat with { Scope = scope.Value } };
            }
            result = editor.Source is null
            ? await _closeOperations.TrackAsync(() => _client.CreateEventAsync(command, token))
            : await _closeOperations.TrackAsync(() => _client.UpdateEventAsync(editor.Source.Id, editor.Source.Version, command, token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        finally { _saving = false; editor.IsSaving = false; OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(IsSaving)); RaiseCommands(); }
        if (result is DesktopCalendarResult<DesktopCalendarEvent>.Succeeded success)
        {
            if (Usage is not null)
            {
                if (editor.Source is null) UsageInstrumentation.Record(Usage, UsageEvent.CalendarEventCreated);
                else if (EventChanged(editor.Source, success.Value)) UsageInstrumentation.Record(Usage, UsageEvent.CalendarEventUpdated);
            }
            if (ReferenceEquals(editor, Editor)) Editor = null;
            if (_active && _sessionAllowsWrites && generation == _generation) await LoadAsync(true, token);
            Announcement = $"Событие «{success.Value.Title}» сохранено.";
            return;
        }
        if (!_active || !_sessionAllowsWrites || generation != _generation || !ReferenceEquals(editor, Editor)) return;
        if (result is DesktopCalendarResult<DesktopCalendarEvent>.VersionConflict)
        {
            RollbackMessage = "Сохранение отменено: подтверждённая версия календаря восстановлена, локальный черновик сохранён.";
            var latest = await _client.GetEventAsync(editor.Source!.Id, token);
            if (_active && _sessionAllowsWrites && generation == _generation && ReferenceEquals(editor, Editor)
                && latest is DesktopCalendarResult<DesktopCalendarEvent>.Succeeded current)
            {
                SelectedEvent = current.Value;
                editor.RebaseSource(current.Value);
                editor.ValidationMessage = "Событие изменено другим пользователем. Серверная версия обновлена, ваш черновик сохранён. Проверьте поля и нажмите «Сохранить» повторно.";
            }
            else if (ReferenceEquals(editor, Editor))
            {
                editor.ValidationMessage = "Событие изменено другим пользователем. Ваш черновик сохранён; обновите серверную версию и повторите сохранение.";
            }
        }
        else if (result is DesktopCalendarResult<DesktopCalendarEvent>.NotFound)
        {
            editor.ValidationMessage = "Событие удалено или стало недоступным. Черновик сохранён; закройте форму и обновите календарь.";
            editor.UpdatePeopleAccess(_capabilities, false);
        }
        else if (result is DesktopCalendarResult<DesktopCalendarEvent>.ValidationFailure validation)
            editor.ValidationMessage = validation.Message;
        else if (result is DesktopCalendarResult<DesktopCalendarEvent>.Forbidden or DesktopCalendarResult<DesktopCalendarEvent>.AuthenticationFailure) HandleFailure(result, Days.Count > 0);
        else
        {
            RollbackMessage = "Сохранение отменено: подтверждённая версия календаря не изменена, локальный черновик сохранён.";
            editor.ValidationMessage = "Не удалось сохранить событие. Повторите попытку.";
        }
    }

    private void ClearSelection() { SelectedItem = null; SelectedEvent = null; }
    private void UpdateSelectionFlags()
    {
        foreach (var item in Days.SelectMany(day => day.Items).Concat(_monthPlans).Distinct())
            item.IsSelected = item.Id == SelectedItem?.Id && item.Source.ItemType == SelectedItem?.Source.ItemType;
    }
    private void ClearProtectedData(bool preserveEditor = false)
    {
        CloseFreeTime(); _freeTimeSearch.Clear(); _freeTimeSettings = null;
        Recurrence?.SetAccess(_capabilities, false);
        ApplyAgendaMonth(null);
        AgendaActionMessage = null;
        if (!_sessionAllowsWrites) _pendingCompletions.Clear();
        Days = Array.Empty<CalendarDayViewModel>();
        ClearSelection();
        if (!preserveEditor) Editor = null;
    }
    private void UpdateEditorAccess() => Editor?.UpdatePeopleAccess(_capabilities, _active && CanRead && _sessionAllowsWrites && _networkAvailable
        && (Editor.Source is null ? _capabilities.Contains("CalendarEvent.Create") : _capabilities.Contains("CalendarEvent.Update")));
    private void RaiseCommands()
    {
        RaiseFreeTimeCommands();
        foreach (var command in new[] { RefreshCommand, PreviousWeekCommand, NextWeekCommand, TodayCommand, DayModeCommand,
            WeekModeCommand, MonthModeCommand, SelectItemCommand, RecordThoughtCommand, NewEventCommand, EditEventCommand,
            SaveEventCommand, CancelEditorCommand, AddAgendaEntryCommand, CompleteAgendaTaskCommand })
            command.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanCreateAgendaTask));
    }
    internal static DateOnly StartOfWeek(DateOnly date, DayOfWeek firstDay = DayOfWeek.Monday) => date.AddDays(-(((int)date.DayOfWeek - (int)firstDay + 7) % 7));
    internal static (DateOnly FirstDate, DateOnly LastDateExclusive) GetVisibleDateRange(DateOnly anchor, CalendarViewMode mode, DayOfWeek firstDay = DayOfWeek.Monday) => mode switch
    {
        CalendarViewMode.Day => (anchor, anchor.AddDays(1)),
        CalendarViewMode.Month => GetMonthVisibleDateRange(anchor, firstDay),
        _ => (StartOfWeek(anchor, firstDay), StartOfWeek(anchor, firstDay).AddDays(7)),
    };
    private static (DateOnly FirstDate, DateOnly LastDateExclusive) GetMonthVisibleDateRange(DateOnly anchor, DayOfWeek firstDay)
    {
        var first = StartOfWeek(new DateOnly(anchor.Year, anchor.Month, 1), firstDay);
        var nextMonth = new DateOnly(anchor.Year, anchor.Month, 1).AddMonths(1);
        var last = StartOfWeek(nextMonth, firstDay);
        return (first, last == nextMonth ? last : last.AddDays(7));
    }
    internal static (DateTimeOffset FromUtc, DateTimeOffset ToUtc) GetUtcRange(DateOnly weekStart, TimeZoneInfo timeZone)
        => GetUtcRange(weekStart, weekStart.AddDays(7), timeZone);
    internal static (DateTimeOffset FromUtc, DateTimeOffset ToUtc) GetUtcRange(DateOnly firstDate, DateOnly lastDateExclusive, TimeZoneInfo timeZone)
    {
        var from = DateTime.SpecifyKind(firstDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        var to = DateTime.SpecifyKind(lastDateExclusive.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        return (new(TimeZoneInfo.ConvertTimeToUtc(from, timeZone), TimeSpan.Zero), new(TimeZoneInfo.ConvertTimeToUtc(to, timeZone), TimeSpan.Zero));
    }
    public void Dispose()
    {
        if (_disposed) return;
        DisposeFreeTime();
        _disposed = true; Deactivate(); Editor = null; Recurrence?.Dispose(); _requestCancellation?.Dispose();
        foreach (var command in new[] { RefreshCommand, PreviousWeekCommand, NextWeekCommand, TodayCommand, DayModeCommand, WeekModeCommand, MonthModeCommand, SelectItemCommand, RecordThoughtCommand, NewEventCommand, EditEventCommand, SaveEventCommand, CancelEditorCommand, AddAgendaEntryCommand, CompleteAgendaTaskCommand }) command.Dispose();
    }
}
