using System.Globalization;
using Task.Desktop.Calendar;
using Task.Desktop.TaskApi;
using Operation = System.Threading.Tasks.Task;

namespace Task.Desktop.ViewModels;

public sealed record CalendarDraftPosition(DateOnly Date, TimeZoneInfo Zone, TimeOnly? Time = null, bool MonthOnly = false);

public sealed record CalendarTotals(int Completed, int Remaining, int Events)
{
    public int Tasks => Completed + Remaining;
    public int Percent => Tasks == 0 ? 0 : 100 * Completed / Tasks;
    public string ProgressText => $"{Completed} из {Tasks}";

    internal static CalendarTotals Count(IEnumerable<CalendarItemViewModel> items)
    {
        var unique = items.DistinctBy(item => (item.Source.ItemType, item.Id)).ToArray();
        return new(unique.Count(item => !item.IsCalendarEvent && item.Source.Status == "completed"),
            unique.Count(item => !item.IsCalendarEvent && item.Source.Status is "new" or "in_progress" or "review"),
            unique.Count(item => item.IsCalendarEvent && item.Source.Status != "cancelled"));
    }
}

public sealed record CalendarAgendaDay(CalendarDayViewModel Day, IReadOnlyList<CalendarItemViewModel> Items, CalendarDraftPosition Position)
{
    public CalendarTotals Totals { get; } = CalendarTotals.Count(Day.Items);
    private IEnumerable<CalendarItemViewModel> Entries => Items.Where(item => item.Source.ScheduledEndDate is null || item.Source.ScheduledEndDate <= item.Source.LocalDate);
    public IEnumerable<CalendarItemViewModel> WeekEntries => Entries.Take(3);
    public IEnumerable<CalendarItemViewModel> MonthEntries => Entries.Take(2);
    public int WeekOverflow => Math.Max(0, Entries.Count() - 3);
    public int MonthOverflow => Math.Max(0, Entries.Count() - 2);
    public string Caption => CultureInfo.GetCultureInfo("ru-RU").TextInfo.ToTitleCase(
        Day.Date.ToString("dddd", CultureInfo.GetCultureInfo("ru-RU")));
    public string DateText => Day.Date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    public string EmptyText => Day.Items.Count == 0 ? "Свободный день" : "Нет записей по фильтрам";
}

public sealed record CalendarAgendaHour(string Label, IReadOnlyList<CalendarItemViewModel> Items, CalendarDraftPosition? Position)
{
    public bool IsEmpty => Items.Count == 0;
    public bool IsChosenSlot { get; init; }
}

public sealed partial class CalendarViewModel
{
    private static readonly string[] AgendaKinds = ["Все записи", "Задачи", "События"];
    private IReadOnlyList<CalendarItemViewModel> _monthPlans = [];
    private string _agendaQuery = "";
    private string _agendaKind = AgendaKinds[0];
    private bool _showFinished = true;
    private bool _showAllHours;
    private CalendarAgendaDay? _agendaDayList;
    private string? _monthPlansMessage;
    private string? _agendaActionMessage;
    private readonly Dictionary<Guid, DesktopTransitionTaskCommand> _pendingCompletions = new();

    public IReadOnlyList<string> AgendaFilters => AgendaKinds;
    public string AgendaQuery { get => _agendaQuery; set { if (SetProperty(ref _agendaQuery, value)) RebuildAgenda(); } }
    public string AgendaKind { get => _agendaKind; set { if (SetProperty(ref _agendaKind, value)) RebuildAgenda(); } }
    public bool ShowFinished { get => _showFinished; set { if (SetProperty(ref _showFinished, value)) RebuildAgenda(); } }
    public bool ShowAllHours { get => _showAllHours; set { if (SetProperty(ref _showAllHours, value)) RebuildAgenda(); } }
    public CalendarAgendaDay? AgendaDayList { get => _agendaDayList; set => SetProperty(ref _agendaDayList, value); }
    public string? MonthPlansMessage { get => _monthPlansMessage; private set => SetProperty(ref _monthPlansMessage, value); }
    public string? AgendaActionMessage { get => _agendaActionMessage; private set => SetProperty(ref _agendaActionMessage, value); }
    public IReadOnlyList<CalendarAgendaDay> AgendaDays { get; private set; } = [];
    public IEnumerable<object> AgendaWeekCards => AgendaDays.Cast<object>().Append(AgendaTotals);
    public IReadOnlyList<CalendarAgendaHour> AgendaHours { get; private set; } = [];
    public IReadOnlyList<CalendarItemViewModel> VisibleMonthPlans { get; private set; } = [];
    public CalendarTotals AgendaTotals { get; private set; } = new(0, 0, 0);
    public CalendarDraftPosition AgendaPosition => new(_eventCreationDate is { } date ? DateOnly.FromDateTime(date) : _selectedDate, _timeZone);
    public CalendarDraftPosition MonthPosition => new(_selectedDate, _timeZone, MonthOnly: true);
    public string MonthPlansTitle => $"На {_selectedDate.ToString("MMMM", CultureInfo.GetCultureInfo("ru-RU"))}, без дня";
    public string AgendaPeriodLabel => ViewMode switch
    {
        CalendarViewMode.Day => "ПЛАН НА ДЕНЬ",
        CalendarViewMode.Month => "ПЛАН НА МЕСЯЦ",
        _ => "ПЛАН НА НЕДЕЛЮ",
    };
    public string AgendaSummaryTitle => ViewMode == CalendarViewMode.Month ? "Итоги месяца" : "Итоги дня";
    public bool ShowWeekCards => ViewMode == CalendarViewMode.Week && Days.Count > 0;
    public bool ShowDayAgenda => ViewMode == CalendarViewMode.Day && Days.Count > 0;
    public bool ShowMonthAgenda => ViewMode == CalendarViewMode.Month && Days.Count > 0;
    public bool HasNoFilterMatches => Days.Count > 0 && AgendaDays.All(day => day.Items.Count == 0)
        && VisibleMonthPlans.Count == 0 && (AgendaQuery.Trim().Length > 0 || AgendaKind != AgendaKinds[0] || !ShowFinished)
        && (Days.Any(day => day.Items.Count > 0) || _monthPlans.Count > 0);
    public bool CanCreateAgendaTask => IsActive && CanRead && _sessionAllowsWrites && _networkAvailable
        && !IsBusy && Editor is null && (CanCreateTaskDraft?.Invoke() ?? false);
    public AsyncCommand AddAgendaEntryCommand { get; private set; } = null!;
    internal Func<bool>? CanCreateTaskDraft { get; set; }
    internal Func<CalendarDraftPosition, CancellationToken, Operation>? CreateTaskDraft { get; set; }
    internal Func<Guid, CancellationToken, Operation>? OpenAgendaTask { get; set; }
    internal IDesktopTasksApiClient? AgendaTasks { get; set; }
    public AsyncCommand CompleteAgendaTaskCommand { get; private set; } = null!;

    private bool MatchesAgenda(CalendarItemViewModel item)
    {
        if ((!ShowFinished && item.IsCompleted) || (AgendaKind == AgendaKinds[1] && item.IsCalendarEvent)
            || (AgendaKind == AgendaKinds[2] && !item.IsCalendarEvent)) return false;
        var query = AgendaQuery.Trim();
        return item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || item.Description?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true
            || item.TimeText.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private void RebuildAgenda()
    {
        AgendaDays = Days.Select(day => new CalendarAgendaDay(day,
            day.Items.Where(MatchesAgenda).OrderBy(item => AgendaHour(item, day.Date)).ThenBy(item => item.Source.StartAtUtc ?? item.Source.EndAtUtc).ToArray(),
            new(day.Date, _timeZone))).ToArray();
        if (AgendaDayList is { } list)
            AgendaDayList = AgendaDays.FirstOrDefault(day => day.Day.Date == list.Day.Date);
        var periodDays = AgendaDays.Where(day => ViewMode != CalendarViewMode.Month || day.Day.IsCurrentMonth);
        VisibleMonthPlans = ViewMode == CalendarViewMode.Month ? _monthPlans.Where(MatchesAgenda).ToArray() : [];
        AgendaTotals = CalendarTotals.Count(periodDays.SelectMany(day => day.Day.Items)
            .Concat(ViewMode == CalendarViewMode.Month ? _monthPlans : []));
        AgendaHours = ShowDayAgenda ? BuildHours(AgendaDays[0]) : [];
        foreach (var name in new[] { nameof(RangeWeeks), nameof(WeekBars), nameof(AgendaDays), nameof(AgendaHours), nameof(VisibleMonthPlans), nameof(AgendaTotals),
            nameof(ShowWeekCards), nameof(ShowDayAgenda), nameof(ShowMonthAgenda), nameof(HasNoFilterMatches), nameof(MonthPosition),
            nameof(MonthPlansTitle), nameof(AgendaPosition), nameof(AgendaPeriodLabel), nameof(AgendaSummaryTitle), nameof(AgendaWeekCards) })
            OnPropertyChanged(name);
        AddAgendaEntryCommand.RaiseCanExecuteChanged();
        CompleteAgendaTaskCommand.RaiseCanExecuteChanged();
    }

    internal void RevealAgendaSlot() => RebuildAgenda();

    private int AgendaHour(CalendarItemViewModel item, DateOnly day)
    {
        if (!item.IsTimelineCandidate || item.Source.ScheduledEndDate != null && day != item.Source.LocalDate) return -1;
        var local = TimeZoneInfo.ConvertTime((item.Source.StartAtUtc ?? item.Source.EndAtUtc)!.Value, _timeZone);
        return DateOnly.FromDateTime(local.DateTime) < day ? 0 : local.Hour;
    }

    private CalendarAgendaHour[] BuildHours(CalendarAgendaDay day)
    {
        var grouped = day.Items.ToLookup(item => AgendaHour(item, day.Day.Date));
        var start = _workdayStart?.Invoke().Hour ?? (TimeOnly.TryParse(_freeTimeSettings?.WorkdayStart, out var from) ? from.Hour : 9);
        var end = TimeOnly.TryParse(_freeTimeSettings?.WorkdayEnd, out var to) ? to.Hour : 18;
        int? slotHour = ChosenFreeTime is { } slot ? TimeZoneInfo.ConvertTime(slot.StartUtc, _timeZone).Hour : null;
        var hours = Enumerable.Range(0, 24).Where(hour => ShowAllHours || (hour >= start && hour <= end)
            || grouped.Contains(hour) || slotHour == hour);
        var rows = hours.Select(hour => new CalendarAgendaHour($"{hour:00}:00", grouped[hour].ToArray(),
            day.Position with { Time = new TimeOnly(hour, 0) })
        { IsChosenSlot = slotHour == hour });
        return grouped.Contains(-1) ? [new("Без времени", grouped[-1].ToArray(), null), .. rows] : rows.ToArray();
    }

    internal async Operation OpenAgendaDayAsync(CalendarAgendaDay day)
    {
        if (!IsActive || !CanRead || IsBusy || !AgendaDays.Contains(day)) return;
        CloseFreeTime();
        SetDateAnchor(day.Day.Date);
        await SetViewModeAsync(CalendarViewMode.Day, CancellationToken.None);
    }

    private DesktopScheduleItemType? GetDraftType(CalendarDraftPosition position)
    {
        if (AgendaKind != AgendaKinds[2] && CanCreateAgendaTask && CreateTaskDraft is not null)
            return DesktopScheduleItemType.Task;
        if (AgendaKind != AgendaKinds[1] && NewEventCommand.CanExecute(position))
            return DesktopScheduleItemType.CalendarEvent;
        return null;
    }

    private async Operation OpenAgendaDraftAsync(object? parameter, CancellationToken token)
    {
        if (parameter is not CalendarDraftPosition position) return;
        switch (GetDraftType(position))
        {
            case DesktopScheduleItemType.Task when CreateTaskDraft is { } create:
                await create(position, token);
                break;
            case DesktopScheduleItemType.CalendarEvent:
                await NewEventCommand.ExecuteAsync(position, token);
                break;
        }
    }

    private void InitializeAgenda()
    {
        AddAgendaEntryCommand = new(OpenAgendaDraftAsync, parameter =>
            parameter is CalendarDraftPosition position && GetDraftType(position) is not null);
        CompleteAgendaTaskCommand = new(CompleteAgendaTaskAsync, CanCompleteAgendaTask);
    }

    private bool CanCompleteAgendaTask(object? parameter) => IsActive && CanRead && !IsBusy && Editor is null
        && _sessionAllowsWrites && _networkAvailable && AgendaTasks is not null
        && (IsPersonal || (_capabilities.Contains("Task.Read") && _capabilities.Contains("Task.ChangeStatus")))
        && parameter is CalendarItemViewModel { IsCalendarEvent: false, IsCompleted: false } item
        && (Days.Any(day => day.Items.Contains(item)) || _monthPlans.Contains(item));

    private async Operation CompleteAgendaTaskAsync(object? parameter, CancellationToken token)
    {
        if (!CanCompleteAgendaTask(parameter) || parameter is not CalendarItemViewModel item || AgendaTasks is not { } client) return;
        var command = _pendingCompletions.GetValueOrDefault(item.Id);
        if (command is null)
        {
            var read = await client.GetTaskByIdAsync(item.Id, token);
            if (!CanCompleteAgendaTask(item)) return;
            if (read is DesktopTasksApiResult<DesktopTaskDto>.AuthenticationFailure) { UpdateSessionState(false); return; }
            if (read is not DesktopTasksApiResult<DesktopTaskDto>.Succeeded { Value: var task } || task.Id != item.Id)
            {
                AgendaActionMessage = "Не удалось открыть задачу для завершения. Проверьте доступ или подключение.";
                return;
            }
            if (!TasksViewModel.IsAllowedTransition(task.Status, DesktopTaskStatus.Completed))
            {
                await LoadAsync(true, token);
                AgendaActionMessage = "Статус задачи изменился. Проверьте обновлённое расписание.";
                return;
            }
            command = new(item.Id, task.Version, DesktopTaskStatus.Completed);
            _pendingCompletions[item.Id] = command;
        }
        var result = await client.TransitionTaskAsync(command, token);
        if (result is DesktopTaskWriteResult<DesktopTaskDto>.AuthenticationFailure) { UpdateSessionState(false); return; }
        var canUpdate = _active && CanRead && _sessionAllowsWrites;
        if (result is DesktopTaskWriteResult<DesktopTaskDto>.Succeeded success
            && success.Value.Id == command.Id && success.Version == success.Value.Version
            && success.Version > command.ExpectedVersion && success.Value.Status == DesktopTaskStatus.Completed)
        {
            _pendingCompletions.Remove(item.Id);
            if (!canUpdate) return;
            await LoadAsync(true, token);
            AgendaActionMessage = $"Задача «{item.Title}» выполнена.";
            return;
        }
        if (result is DesktopTaskWriteResult<DesktopTaskDto>.VersionConflict or DesktopTaskWriteResult<DesktopTaskDto>.InvalidTransition
            or DesktopTaskWriteResult<DesktopTaskDto>.NotFound or DesktopTaskWriteResult<DesktopTaskDto>.Forbidden
            or DesktopTaskWriteResult<DesktopTaskDto>.IdempotencyConflict or DesktopTaskWriteResult<DesktopTaskDto>.ValidationFailure
            or DesktopTaskWriteResult<DesktopTaskDto>.PreconditionRequired)
        {
            _pendingCompletions.Remove(item.Id);
            if (!canUpdate) return;
            await LoadAsync(true, token);
            AgendaActionMessage = "Задача изменилась или вам недоступно завершение. Проверьте обновлённое расписание.";
            return;
        }
        if (canUpdate) AgendaActionMessage = "Сервер не подтвердил завершение. Повторите действие после восстановления связи.";
    }

    private async System.Threading.Tasks.Task<DesktopTasksApiResult<DesktopTaskPage>?> ReadAgendaMonthAsync(CancellationToken token)
    {
        if (ViewMode != CalendarViewMode.Month || AgendaTasks is not { } client || !(IsPersonal || _capabilities.Contains("Task.Read")))
            return null;
        return await client.GetMonthlyTasksAsync(_selectedDate.ToString("yyyy-MM", CultureInfo.InvariantCulture), token);
    }

    private void ApplyAgendaMonth(DesktopTasksApiResult<DesktopTaskPage>? result)
    {
        _monthPlans = (IsPersonal || _capabilities.Contains("Task.Read")) && result is DesktopTasksApiResult<DesktopTaskPage>.Succeeded page
            ? page.Value.Items.Where(task => task.StartAtUtc is null && task.Card?.ScheduledDate is null && task.CalendarNoteDate is null)
                .Select(task => new CalendarItemViewModel(new(task.Id, DesktopScheduleItemType.Task, task.Title,
                    _selectedDate, null, null, true, null,
                    task.Status == DesktopTaskStatus.InProgress ? "in_progress" : task.Status.ToString().ToLowerInvariant(),
                    (DesktopCalendarPriority)task.Priority, task.RecurrenceSeriesId, task.Card?.Description), null, _timeZone)).ToArray()
            : [];
        MonthPlansMessage = result is not null and not DesktopTasksApiResult<DesktopTaskPage>.Succeeded
            ? "Не удалось загрузить задачи месяца без дня." : null;
        foreach (var task in _monthPlans.Where(task => task.Source.Status == "completed"))
            _pendingCompletions.Remove(task.Id);
    }
}
