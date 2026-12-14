using System.Globalization;
using System.ComponentModel;
using System.Text.Json.Nodes;
using Task.Desktop.TaskApi;

using Task.Desktop.Work;

namespace Task.Desktop.ViewModels;

public enum TasksScreenState
{
    Inactive,
    InitialLoading,
    Loaded,
    Empty,
    Refreshing,
    LoadingNextPage,
    Error,
    Forbidden,
    InvalidCursor,
    SessionEnded,
    Cancelled,
}

public enum TaskDetailsState
{
    None,
    Loading,
    Loaded,
    NotFound,
    Error,
}

public enum TaskVisualTone
{
    Neutral,
    Brand,
    Success,
    Warning,
    Critical,
}

public sealed class TaskDisplayLookup
{
    public static TaskDisplayLookup Empty { get; } = new(
        new Dictionary<Guid, string>(),
        new Dictionary<Guid, string>());

    private TaskDisplayLookup(IReadOnlyDictionary<Guid, string> projects, IReadOnlyDictionary<Guid, string> people)
    {
        Projects = projects;
        People = people;
    }

    public IReadOnlyDictionary<Guid, string> Projects { get; }
    public IReadOnlyDictionary<Guid, string> People { get; }

    public static TaskDisplayLookup From(JsonObject body)
    {
        static IReadOnlyDictionary<Guid, string> Read(JsonObject source, string key) =>
            (source[key]?.AsArray() ?? [])
                .Where(node => Guid.TryParse(node?["id"]?.ToString(), out _) && !string.IsNullOrWhiteSpace(node?["name"]?.ToString()))
                .ToDictionary(node => Guid.Parse(node!["id"]!.ToString()), node => node!["name"]!.ToString());

        return new TaskDisplayLookup(Read(body, "projects"), Read(body, "people"));
    }
}

/// <summary>Localized, display-only projection of a validated Task API DTO.</summary>
public sealed class TaskItemViewModel
{
    private static readonly CultureInfo RussianCulture = CultureInfo.GetCultureInfo("ru-RU");

    public TaskItemViewModel(DesktopTaskDto task, TaskDisplayLookup? lookup = null, TaskCompletionFeedback? completionFeedback = null)
    {
        CompletionFeedback = completionFeedback;
        ArgumentNullException.ThrowIfNull(task);
        lookup ??= TaskDisplayLookup.Empty;
        DisplayLookup = lookup;
        Source = task;
        IsOverdue = Task.Domain.TaskRules.IsOverdue(task.DeadlineAtUtc, task.Card, DateTimeOffset.UtcNow)
            && task.Status is not DesktopTaskStatus.Completed and not DesktopTaskStatus.Cancelled;
        StatusText = IsOverdue ? "Просрочена" : LocalizeStatus(task.Status);
        PriorityText = LocalizePriority(task.Priority);
        DeadlineText = task.Card?.DeadlineDate?.ToString("dd.MM.yyyy") ?? FormatDate(task.DeadlineAtUtc, "Без срока");
        UpdatedText = FormatDate(task.UpdatedAtUtc, "Не указано");
        StatusIconKey = IsOverdue ? "Task.Icon.Info" : StatusIcon(task.Status);
        StatusTone = IsOverdue ? TaskVisualTone.Critical : StatusVisualTone(task.Status);
        PriorityIconKey = PriorityIcon(task.Priority);
        PriorityTone = PriorityVisualTone(task.Priority);
        ProjectText = ResolveProject(task, lookup);
        AssigneeText = ResolveAssignees(task, lookup);
        AssigneeInitials = Initials(AssigneeText, task.AssigneeIds.Count);
        AutomationName = $"{task.Title}. Проект: {ProjectText}. Исполнитель: {AssigneeText}. Статус: {StatusText}. Приоритет: {PriorityText}. Срок: {DeadlineText}.";
    }

    public bool CanMoveToTrash => Source.Status is DesktopTaskStatus.Completed or DesktopTaskStatus.Cancelled;
    public DesktopTaskDto Source { get; }

    public Guid Id => Source.Id;

    public string Title => Source.Title;

    public TaskCompletionFeedback? CompletionFeedback { get; }
    internal TaskDisplayLookup DisplayLookup { get; }
    public string StatusText { get; }

    public string PriorityText { get; }

    public string DeadlineText { get; }
    public string ReminderText => TaskReminderDisplay.Text(Source);

    public string UpdatedText { get; }

    public string StatusIconKey { get; }

    public TaskVisualTone StatusTone { get; }

    public string PriorityIconKey { get; }

    public TaskVisualTone PriorityTone { get; }

    public string ProjectText { get; }

    public string AssigneeText { get; }

    public string AssigneeInitials { get; }

    public bool HasAssignee => Source.AssigneeIds.Count > 0;

    public bool IsOverdue { get; }

    public string AutomationName { get; }

    internal static string LocalizeStatus(DesktopTaskStatus status) => status switch
    {
        DesktopTaskStatus.New => "Запланирована",
        DesktopTaskStatus.InProgress => "В работе",
        DesktopTaskStatus.Review => "На проверке",
        DesktopTaskStatus.Completed => "Завершена",
        DesktopTaskStatus.Cancelled => "Отменена",
        _ => "Неизвестно",
    };

    internal static string LocalizePriority(DesktopTaskPriority priority) => priority switch
    {
        DesktopTaskPriority.Low => "Низкий",
        DesktopTaskPriority.Normal => "Обычный",
        DesktopTaskPriority.High => "Высокий",
        DesktopTaskPriority.Critical => "Критический",
        _ => "Неизвестно",
    };

    internal static string StatusIcon(DesktopTaskStatus status) => status switch
    {
        DesktopTaskStatus.New => "Task.Icon.Status.New",
        DesktopTaskStatus.InProgress => "Task.Icon.Status.InProgress",
        DesktopTaskStatus.Review => "Task.Icon.Status.Review",
        DesktopTaskStatus.Completed => "Task.Icon.Status.Completed",
        DesktopTaskStatus.Cancelled => "Task.Icon.Status.Cancelled",
        _ => "Task.Icon.Info",
    };

    internal static TaskVisualTone StatusVisualTone(DesktopTaskStatus status) => status switch
    {
        DesktopTaskStatus.InProgress => TaskVisualTone.Brand,
        DesktopTaskStatus.Review => TaskVisualTone.Warning,
        DesktopTaskStatus.Completed => TaskVisualTone.Success,
        _ => TaskVisualTone.Neutral,
    };

    internal static string PriorityIcon(DesktopTaskPriority priority) => priority switch
    {
        DesktopTaskPriority.Low => "Task.Icon.Priority.Low",
        DesktopTaskPriority.Normal => "Task.Icon.Priority.Normal",
        DesktopTaskPriority.High => "Task.Icon.Priority.High",
        DesktopTaskPriority.Critical => "Task.Icon.Priority.Critical",
        _ => "Task.Icon.Info",
    };

    internal static TaskVisualTone PriorityVisualTone(DesktopTaskPriority priority) => priority switch
    {
        DesktopTaskPriority.Low => TaskVisualTone.Success,
        DesktopTaskPriority.Normal => TaskVisualTone.Warning,
        DesktopTaskPriority.High or DesktopTaskPriority.Critical => TaskVisualTone.Critical,
        _ => TaskVisualTone.Neutral,
    };

    internal static string FormatDate(DateTimeOffset? value, string emptyText) => value.HasValue
        ? value.Value.ToLocalTime().ToString("g", RussianCulture)
        : emptyText;

    private static string ResolveProject(DesktopTaskDto task, TaskDisplayLookup lookup)
    {
        if (task.Card?.ProjectId is not Guid projectId) return "Без проекта";
        return lookup.Projects.TryGetValue(projectId, out var name) ? name : "Проект назначен";
    }

    private static string ResolveAssignees(DesktopTaskDto task, TaskDisplayLookup lookup)
    {
        if (task.AssigneeIds.Count == 0) return "Не назначен";
        var names = task.AssigneeIds.Select(id => lookup.People.GetValueOrDefault(id)).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
        if (names.Length == task.AssigneeIds.Count) return string.Join(", ", names);
        return task.AssigneeIds.Count == 1 ? "1 исполнитель" : $"{task.AssigneeIds.Count} исполнителя";
    }

    private static string Initials(string text, int count)
    {
        if (count == 0) return "—";
        if (char.IsDigit(text[0])) return count.ToString(CultureInfo.InvariantCulture);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(words.Take(2).Select(word => char.ToUpperInvariant(word[0])));
    }
}

/// <summary>Localized fields shown in the selected-task detail area.</summary>
public sealed class TaskDetailsViewModel
{
    public DesktopTaskDto Source { get; }
    public string Description => Source.Card?.Description ?? "Описание не добавлено";
    public string PlanningText => $"Дата: {Source.Card?.ScheduledDate?.ToString("dd.MM.yyyy") ?? "не указана"} · "
        + (Source.Card?.PlannedDurationMinutes is { } minutes ? $"Длительность: {minutes} мин" : "Длительность: не указана");
    public string CompletedText => TaskItemViewModel.FormatDate(Source.CompletedAtUtc, "Не завершена");
    public string RecurrenceText => Source.RecurrenceSeriesId is null ? "Не повторяется" : "Задача повторяющейся серии";
    public TaskDetailsViewModel(DesktopTaskDto task, TaskDisplayLookup? lookup = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        lookup ??= TaskDisplayLookup.Empty;
        Source = task;
        Id = task.Id;
        Title = task.Title;
        StatusText = TaskItemViewModel.LocalizeStatus(task.Status);
        PriorityText = TaskItemViewModel.LocalizePriority(task.Priority);
        StartText = task.Card?.ScheduledEndDate is { } end
            ? $"{task.Card.ScheduledDate:dd.MM.yyyy} – {end:dd.MM.yyyy} {task.Card.StartTimeLocal:HH:mm}".TrimEnd()
            : task.StartAtUtc.HasValue ? TaskItemViewModel.FormatDate(task.StartAtUtc, "Без даты")
            : task.Card?.ScheduledDate?.ToString("dd.MM.yyyy") ?? "Без даты";
        DeadlineText = task.Card?.DeadlineDate?.ToString("dd.MM.yyyy") ?? TaskItemViewModel.FormatDate(task.DeadlineAtUtc, "Без срока");
        CreatedText = TaskItemViewModel.FormatDate(task.CreatedAtUtc, "Не указано");
        UpdatedText = TaskItemViewModel.FormatDate(task.UpdatedAtUtc, "Не указано");
        StatusIconKey = TaskItemViewModel.StatusIcon(task.Status);
        StatusTone = TaskItemViewModel.StatusVisualTone(task.Status);
        PriorityIconKey = TaskItemViewModel.PriorityIcon(task.Priority);
        PriorityTone = TaskItemViewModel.PriorityVisualTone(task.Priority);
        ProjectText = task.Card?.ProjectId is Guid projectId
            ? lookup.Projects.GetValueOrDefault(projectId) ?? "Проект назначен"
            : "Без проекта";
        AssigneeText = task.AssigneeIds.Count == 0
            ? "Не назначен"
            : string.Join(", ", task.AssigneeIds.Select(id => lookup.People.GetValueOrDefault(id) ?? "Участник вне результатов поиска"));
        AutomationName = $"{Title}. Статус: {StatusText}. Приоритет: {PriorityText}. Срок: {DeadlineText}.";
    }

    public Guid Id { get; }

    public string Title { get; }

    public string StatusText { get; }

    public string PriorityText { get; }

    public string StartText { get; }

    public string DeadlineText { get; }
    public string ReminderText => TaskReminderDisplay.Text(Source);

    public string CreatedText { get; }

    public string UpdatedText { get; }

    public string StatusIconKey { get; }

    public TaskVisualTone StatusTone { get; }

    public string PriorityIconKey { get; }

    public TaskVisualTone PriorityTone { get; }

    public string ProjectText { get; }

    public string AssigneeText { get; }

    public string AutomationName { get; }
}

/// <summary>
/// Read-only task screen state. Network and session access stay behind
/// <see cref="IDesktopTasksApiClient"/>; the view model only coordinates presentation.
/// </summary>
public sealed partial class TasksViewModel : ViewModelBase, IDisposable, Controls.IQuickDeleteFeedback
{
    public event Action<string, Func<System.Threading.Tasks.Task>>? Deleted;

    private readonly IDesktopTasksApiClient _client;
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private readonly HashSet<string> _capabilities;

    private IReadOnlyList<TaskItemViewModel> _items = Array.Empty<TaskItemViewModel>();
    private IReadOnlyList<DesktopTaskDto> _allTasks = Array.Empty<DesktopTaskDto>();
    private TaskDisplayLookup _displayLookup = TaskDisplayLookup.Empty;
    private IReadOnlyList<TaskProjectFilter> _projectFilters = [TaskProjectFilter.AllProjects];
    private DesktopTaskStatus? _selectedStatusFilter;
    private TaskProjectFilter _selectedProjectFilter = TaskProjectFilter.AllProjects;
    private DesktopTaskPriority? _selectedPriorityFilter;
    private TaskDeadlineFilter _selectedDeadlineFilter;
    private TaskSortOrder _selectedSortOrder = TaskSortOrder.UpdatedNewest;
    private readonly TimeProvider _filterTimeProvider;
    private TaskItemViewModel? _selectedItem;
    private bool _replacingFilteredItems;
    private TaskDetailsViewModel? _selectedDetails;
    private TasksScreenState _state = TasksScreenState.Inactive;
    private TaskDetailsState _detailsState;
    private string? _screenMessage;
    private string _detailMessage = "Выберите задачу в списке.";
    private string? _nextCursor;
    private CancellationTokenSource? _activationCancellation;
    private long _activationGeneration;
    private CancellationTokenSource? _detailCancellation;
    private long _detailGeneration;
    private bool _isActive;
    private bool _hasLoaded;
    private bool _disposed;
    private DateTimeOffset? _lastSuccessfulRefreshAt;
    internal RecurrencePaneViewModel? InlineSeries { get; set; }
    private TaskEditorViewModel? _editor;
    private object? _pendingEditorCommand;
    private long _pendingEditorRevision = -1;
    private CancellationTokenSource? _mutationCancellation;
    private long _mutationGeneration;
    private bool _isMutationBusy;
    private bool _writePermissionChanged;
    private bool _sessionAllowsWrites = true;
    private bool _networkAvailable = true;
    private DesktopTaskStatus? _pendingTransition;
    private DesktopTransitionTaskCommand? _pendingTransitionCommand;
    private bool _transitionRetryAvailable = true;
    private string _transitionReason = string.Empty;
    private string? _announcement;
    private Guid? _savedTaskId;
    private bool _showCreateSuccess;
    private bool _savedTaskOpened;
    private Action<TaskEditorViewModel>? _createContext, _savedCreateContext;
    private readonly Func<bool> _completionMotionEnabled;
    private readonly Func<TimeSpan, global::System.Threading.Tasks.Task> _completionDelay;

    private readonly TaskDocumentAccess? _taskDocuments;
    private Infrastructure.ViewStateStore? _viewState;

    public TasksViewModel(
        IDesktopTasksApiClient client,
        IEnumerable<string>? capabilities = null,
        Func<bool>? completionMotionEnabled = null,
        Func<TimeSpan, global::System.Threading.Tasks.Task>? completionDelay = null,
        TimeProvider? filterTimeProvider = null, DesktopWorkApiClient? work = null)
    {
        _filterTimeProvider = filterTimeProvider ?? TimeProvider.System;
        if (work is not null) _taskDocuments = new(work, work);
        _completionMotionEnabled = completionMotionEnabled ?? (() => System.Windows.SystemParameters.ClientAreaAnimation
            && !System.Windows.SystemParameters.HighContrast);
        _completionDelay = completionDelay ?? (duration => global::System.Threading.Tasks.Task.Delay(duration));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _capabilities = new HashSet<string>(capabilities ?? [], StringComparer.Ordinal);
        RefreshCommand = new AsyncCommand(
            async (_, token) => await RefreshAsync(token).ConfigureAwait(true),
            _ => IsActive && !IsBusy);
        OpenSavedTaskCommand = new AsyncCommand(
            async (_, _) =>
            {
                if (_savedTaskId is not { } id) return;
                await OpenByIdAsync(id, keepFiltersIfVisible: true).ConfigureAwait(true);
                if (SelectedItem?.Id != id) return;
                _savedTaskOpened = true;
                NotifySavedTask();
                RowDetailsRequested?.Invoke();
            },
            _ => ShowSavedTaskAction && IsActive && _sessionAllowsWrites && _networkAvailable
                && _capabilities.Contains("Task.Read") && Editor is null && !IsBusy && !IsMutationBusy);
        LoadMoreCommand = new AsyncCommand(
            async (_, token) => await LoadNextPageAsync(token).ConfigureAwait(true),
            _ => IsActive && !IsBusy && HasNextPage);
        NewTaskCommand = new AsyncCommand(
            async (p, token) =>
            {
                Action<TaskEditorViewModel>? context = p switch
                {
                    TaskChoice { Id: { } id } project => draft => draft.Card.SeedProject(id, project.Name),
                    Calendar.FreeTimeSlot slot => draft => draft.SeedCalendarSlot(slot),
                    CalendarDraftPosition position => draft => draft.SeedCalendarPosition(position),
                    DateOnly date => draft =>
                    {
                        draft.Card.Date = date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                        draft.SetStatus($"Черновик запланирован на {date:dd.MM.yyyy}. Сохраните задачу после проверки.");
                    }
                    ,
                    _ => null,
                };
                await OpenNewDraftAsync(context, token);
            },
            _ => CanOpenCreateEditor);
        CreateAnotherTaskCommand = new AsyncCommand((_, token) => OpenNewDraftAsync(_savedCreateContext, token),
            _ => ShowCreateSuccess && CanOpenCreateEditor);
        EditTaskCommand = new AsyncCommand(
            async (_, token) => { OpenEditEditor(); await LoadEditorOptionsAsync(token); },
            _ => CanEdit && CanOpenTaskAction);
        OpenRowCommand = new(async (p, token) =>
        {
            if (p is not TaskItemViewModel row) return;
            SelectedItem = row;
            await _detailsLoadTask.WaitAsync(token);
            if (SelectedItem?.Id != row.Id || !CanOpenTaskAction) return;
            if (DetailsState == TaskDetailsState.Loaded && EditTaskCommand.CanExecute(null)) await EditTaskCommand.ExecuteAsync(cancellationToken: token);
            else RowDetailsRequested?.Invoke();
        }, p => CanOpenTaskAction && Workspace?.IsBusy != true && _capabilities.Contains("Task.Read") && p is TaskItemViewModel row && Items.Contains(row));
        AddSubtaskCommand = new(async (_, token) =>
        {
            if (SelectedDetails is not { } parent) return;
            await OpenNewDraftAsync(draft => draft.Card.SeedParent(parent.Id, parent.Source.Title), token);
        }, _ => CanAddSubtask);
        CreateSimilarTaskCommand = new AsyncCommand(OpenSimilarEditorAsync, _ => CanCreateSimilar);
        LoadOptionsCommand = new AsyncCommand(async (_, token) => await LoadEditorOptionsAsync(token), _ => Editor is not null && !IsMutationBusy);
        SaveEditorCommand = new AsyncCommand(
            async (_, token) => await SaveEditorAsync(token).ConfigureAwait(true),
            _ => CanSaveEditor);
        CancelEditorCommand = new AsyncCommand(
            (_, _) => { RequestCloseEditor(); return global::System.Threading.Tasks.Task.CompletedTask; },
            _ => Editor is not null && !IsMutationBusy);
        DiscardEditorCommand = new AsyncCommand(
            (_, _) => { CloseEditor(); return global::System.Threading.Tasks.Task.CompletedTask; },
            _ => Editor is not null && !IsMutationBusy);
        ContinueEditingCommand = new AsyncCommand(
            (_, _) => { Editor?.ShowDiscardConfirmation(false); return global::System.Threading.Tasks.Task.CompletedTask; },
            _ => Editor is not null && !IsMutationBusy);
        ReloadConflictCommand = new AsyncCommand(
            async (_, token) => await ReloadConflictAsync(token).ConfigureAwait(true),
            _ => Editor?.HasConflict == true && !IsMutationBusy);
        TransitionCommand = new AsyncCommand(
            (parameter, _) => { BeginTransition(parameter); return global::System.Threading.Tasks.Task.CompletedTask; },
            CanBeginTransition);
        ConfirmTransitionCommand = new AsyncCommand(
            async (_, token) => await ConfirmTransitionAsync(token).ConfigureAwait(true),
            _ => CanConfirmTransition);
        CancelTransitionCommand = new AsyncCommand(
            (_, _) => { ClearTransition(); return global::System.Threading.Tasks.Task.CompletedTask; },
            _ => PendingTransition.HasValue && !IsMutationBusy);
        ResetFiltersCommand = new AsyncCommand(
            (_, _) =>
            {
                ResetFilters();
                return global::System.Threading.Tasks.Task.CompletedTask;
            },
            _ => HasActiveFilters);
        SaveMyViewCommand = new AsyncCommand((_, _) => { SaveMyView(); return global::System.Threading.Tasks.Task.CompletedTask; }, _ => IsActive && _viewState?.Ready.IsCompletedSuccessfully == true);
        ApplyMyViewCommand = new AsyncCommand((_, _) => { ApplyMyView(); return global::System.Threading.Tasks.Task.CompletedTask; }, _ => HasMyView);
        DeleteMyViewCommand = new((_, _) =>
        {
            _viewState?.DeleteTaskListView("corporate", NotifyMyViewChanged, Deleted);
            return System.Threading.Tasks.Task.CompletedTask;
        }, _ => HasMyView);
    }

    public IReadOnlyList<TaskFilterOption<DesktopTaskStatus?>> StatusFilters { get; } =
        [new(null, "Все"), .. Enum.GetValues<DesktopTaskStatus>()
            .Select(value => new TaskFilterOption<DesktopTaskStatus?>(value, TaskItemViewModel.LocalizeStatus(value)))];
    public IReadOnlyList<TaskFilterOption<DesktopTaskPriority?>> PriorityFilters { get; } =
        [new(null, "Все"), .. Enum.GetValues<DesktopTaskPriority>()
            .Select(value => new TaskFilterOption<DesktopTaskPriority?>(value, TaskItemViewModel.LocalizePriority(value)))];
    public IReadOnlyList<TaskFilterOption<TaskDeadlineFilter>> DeadlineFilters { get; } =
        [new(TaskDeadlineFilter.All, "Все"), new(TaskDeadlineFilter.Overdue, "Просроченные"),
         new(TaskDeadlineFilter.Today, "На сегодня"), new(TaskDeadlineFilter.NextSevenDays, "Ближайшие 7 дней"),
         new(TaskDeadlineFilter.NoDeadline, "Без срока")];

    public IReadOnlyList<TaskProjectFilter> ProjectFilters
    {
        get => _projectFilters;
        private set { _projectFilters = value; OnPropertyChanged(); }
    }

    public IReadOnlyList<TaskFilterOption<TaskSortOrder>> SortOrders { get; } =
        [new(TaskSortOrder.UpdatedNewest, "Изменены недавно"),
         new(TaskSortOrder.UpdatedOldest, "Изменены раньше"),
         new(TaskSortOrder.DeadlineNearest, "Срок: ближайшие"),
         new(TaskSortOrder.DeadlineLatest, "Срок: поздние"),
         new(TaskSortOrder.PriorityHighest, "Приоритет: высокий"),
         new(TaskSortOrder.PriorityLowest, "Приоритет: низкий"),
         new(TaskSortOrder.TitleAscending, "Название: А–Я"),
         new(TaskSortOrder.TitleDescending, "Название: Я–А")];

    public TaskSortOrder SelectedSortOrder
    {
        get => _selectedSortOrder;
        set { if (Enum.IsDefined(value) && SetProperty(ref _selectedSortOrder, value)) ApplyLocalFilters(); }
    }

    public DesktopTaskStatus? SelectedStatusFilter
    {
        get => _selectedStatusFilter;
        set { if (SetProperty(ref _selectedStatusFilter, value)) ApplyLocalFilters(); }
    }
    public TaskProjectFilter SelectedProjectFilter
    {
        get => _selectedProjectFilter;
        set
        {
            // WPF can briefly clear selection while ItemsSource is being replaced.
            if (value is not null && SetProperty(ref _selectedProjectFilter, value)) ApplyLocalFilters();
        }
    }
    public DesktopTaskPriority? SelectedPriorityFilter
    {
        get => _selectedPriorityFilter;
        set { if (SetProperty(ref _selectedPriorityFilter, value)) ApplyLocalFilters(); }
    }
    public TaskDeadlineFilter SelectedDeadlineFilter
    {
        get => _selectedDeadlineFilter;
        set { if (SetProperty(ref _selectedDeadlineFilter, value)) ApplyLocalFilters(); }
    }

    private void ResetFilters()
    {
        _selectedStatusFilter = null;
        _selectedProjectFilter = TaskProjectFilter.AllProjects;
        _selectedPriorityFilter = null;
        _selectedDeadlineFilter = TaskDeadlineFilter.All;
        OnPropertyChanged(nameof(SelectedStatusFilter));
        OnPropertyChanged(nameof(SelectedProjectFilter));
        OnPropertyChanged(nameof(SelectedPriorityFilter));
        OnPropertyChanged(nameof(SelectedDeadlineFilter));
        ApplyLocalFilters();
    }

    private void ApplyLocalFilters()
    {
        // Changing a local filter must not initiate a detail request for another row.
        ApplyFilters(SelectedItem?.Id, localOnly: true);
        NotifyFilterState();
        OnPropertyChanged(nameof(SavedTaskHiddenByFilters));
    }

    public bool HasActiveFilters => SelectedStatusFilter.HasValue || !SelectedProjectFilter.IsAll
        || SelectedPriorityFilter.HasValue || SelectedDeadlineFilter != TaskDeadlineFilter.All;
    public bool IsFilteredEmpty => HasActiveFilters && _hasLoaded && (_allTasks.Count > 0 || HasNextPage)
        && Items.Count == 0 && !IsFailureState && !IsInitialLoading;

    public IReadOnlyList<TaskItemViewModel> Items
    {
        get => _items;
        private set
        {
            _items = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(DisplayedCountText));
            OnPropertyChanged(nameof(LoadedTaskCountText));
            OnPropertyChanged(nameof(ShowBlockingState));
            OnPropertyChanged(nameof(ShowInlineMessage));
            OnPropertyChanged(nameof(IsFilteredEmpty));
        }
    }

    public TaskItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (_replacingFilteredItems && value is null) return;
            if (!SetProperty(ref _selectedItem, value))
            {
                return;
            }

            ClearTransition();
            if (_refreshingDocumentTask is null || value?.Id != _refreshingDocumentTask)
                BeginLoadDetails(value);
            NotifyMutationState();
        }
    }

    public TaskEditorViewModel? Editor
    {
        get => _editor;
        private set
        {
            if (_editor is not null)
            {
                _editor.PropertyChanged -= OnEditorPropertyChanged;
            }

            if (SetProperty(ref _editor, value) && _editor is not null)
            {
                _editor.PropertyChanged += OnEditorPropertyChanged;
                if (InlineSeries != null) _ = InlineSeries.LoadInlineAsync(_editor);
            }

            OnPropertyChanged(nameof(HasEditor));
            NotifyMutationState();
        }
    }

    public bool HasEditor => Editor is not null;

    internal bool HasUnconfirmedMutation => _pendingEditorCommand is not null || _pendingTransitionCommand is not null;

    public bool IsMutationBusy
    {
        get => _isMutationBusy;
        private set
        {
            if (SetProperty(ref _isMutationBusy, value))
            {
                if (Editor is not null) Editor.IsBusy = value;
                NotifyMutationState();
            }
        }
    }

    public bool CanCreate => CanWrite("Task.Create");
    public bool CanSelectTaskRows => Editor is null && !IsMutationBusy
        && Workspace?.IsChangingDocuments != true
        && string.IsNullOrEmpty(Workspace?.CheckText) && string.IsNullOrEmpty(Workspace?.Comment);
    public bool CanOpenTaskAction => IsActive && !IsBusy && !IsMutationBusy && Editor is null
        && !PendingTransition.HasValue
        && Workspace?.IsChangingDocuments != true
        && string.IsNullOrEmpty(Workspace?.CheckText) && string.IsNullOrEmpty(Workspace?.Comment);
    public bool CanOpenCreateEditor => CanCreate && CanOpenTaskAction && Workspace?.IsBusy != true;
    public bool CanAddSubtask => CanOpenCreateEditor && _capabilities.Contains("Task.Read")
        && DetailsState == TaskDetailsState.Loaded && SelectedDetails?.Id == SelectedItem?.Id
        && SelectedDetails is { Source.Status: not DesktopTaskStatus.Completed and not DesktopTaskStatus.Cancelled } && SelectedDetails.Source.Card?.ParentTaskId is null;
    public string SubtaskActionHint => !CanOpenCreateEditor ? CreateActionHint
        : !CanAddSubtask ? "Подзадачу можно добавить только к доступной незавершённой задаче верхнего уровня."
        : "Открыть форму с выбранной родительской задачей.";
    public AsyncCommand OpenRowCommand { get; }
    public AsyncCommand AddSubtaskCommand { get; }
    public event Action? RowDetailsRequested;
    internal bool CanOpenFromMonthlyPlan => CanSelectTaskRows && _sessionAllowsWrites && _networkAvailable && _capabilities.Contains("Task.Read");
    internal MonthlyTasksViewModel CreateMonthlyPlan(Func<bool> isConnected,
        Func<Guid, CancellationToken, global::System.Threading.Tasks.Task<bool>> open) =>
        new(_client, () => isConnected() && CanCreateFromShell, () => isConnected() && CanOpenFromMonthlyPlan, open,
            documents: _taskDocuments, canOpenFolders: () => isConnected() && CanOpenFromMonthlyPlan &&
                _capabilities.Contains("ObjectLink.Read") && _capabilities.Contains("FileCatalog.Read") && _capabilities.Contains("FileReference.Open"));

    internal async global::System.Threading.Tasks.Task<bool> OpenMonthlyTaskAsync(Guid id)
    {
        await OpenByIdAsync(id);
        if (SelectedItem?.Id != id) return false;
        await _detailsLoadTask;
        if (!IsActive || SelectedItem?.Id != id) return false;
        RowDetailsRequested?.Invoke();
        return true;
    }
    public bool CanCreateSimilar => CanCreate && _capabilities.Contains("Task.Read")
        && DetailsState == TaskDetailsState.Loaded && SelectedDetails?.Id == SelectedItem?.Id
        && SelectedItem is not null && !HasEditor && !IsMutationBusy;
    public bool CanCreateFromShell => _sessionAllowsWrites
        && _networkAvailable
        && !_writePermissionChanged
        && _capabilities.Contains("Task.Create")
        && State is not TasksScreenState.SessionEnded and not TasksScreenState.Forbidden;
    public bool CanUpdate => CanWrite("Task.Update");
    public bool CanChangeStatus => CanWrite("Task.ChangeStatus");
    public bool IsReadOnly => !CanCreate && !CanUpdate && !CanChangeStatus;
    public string WriteAccessText => !_networkAvailable
        ? "Сервер недоступен. Подтверждённые задачи доступны только для просмотра."
        : IsReadOnly
        ? "Доступен только просмотр задач. Для изменений нужны соответствующие права."
        : "Изменения сохраняются на сервере компании.";
    public string CreateActionHint => !_networkAvailable ? "Подключитесь к серверу, чтобы создать задачу."
        : !_sessionAllowsWrites ? "Войдите снова, чтобы создать задачу."
        : !_capabilities.Contains("Task.Create") || _writePermissionChanged ? "У вас нет разрешения создавать задачи."
        : Editor is not null ? "Сначала сохраните или закройте открытую форму."
        : !string.IsNullOrEmpty(Workspace?.CheckText) || !string.IsNullOrEmpty(Workspace?.Comment) ? "Сначала сохраните текст комментария или чек-листа."
        : IsBusy || IsMutationBusy || Workspace?.IsBusy == true ? "Дождитесь завершения текущего действия."
        : "Создать задачу";
    public bool CanEdit => IsActive && CanUpdate && SelectedItem is { Source.Status: not DesktopTaskStatus.Completed and not DesktopTaskStatus.Cancelled }
        && (SelectedDetails?.Id != SelectedItem.Id || SelectedDetails.Source.Status is not (DesktopTaskStatus.Completed or DesktopTaskStatus.Cancelled))
        && !IsMutationBusy && Workspace?.IsChangingDocuments != true;
    public bool CanTrashRows => CanUpdate && CanOpenTaskAction && Workspace?.IsBusy != true;
    public bool CanTrash => CanTrashRows && SelectedItem?.CanMoveToTrash == true;

    public System.Threading.Tasks.Task<long?> TrashTaskAsync(TaskItemViewModel item, CancellationToken cancellationToken = default) =>
        CanTrashRows && item.CanMoveToTrash && Items.Contains(item)
            ? TrashTaskCoreAsync(item.Id, item.Source.Version, cancellationToken)
            : System.Threading.Tasks.Task.FromResult<long?>(null);

    public async System.Threading.Tasks.Task<long?> TrashSubtaskAsync(TaskWorkspaceItem row, CancellationToken cancellationToken = default)
    {
        var workspace = Workspace;
        if (!CanTrashRows || row.TrashableTaskVersion is not long version || workspace is null ||
            !workspace.Subtasks.Any(current => ReferenceEquals(current, row))) return null;
        var receipt = await TrashTaskCoreAsync(row.Id, version, cancellationToken);
        if (receipt.HasValue && ReferenceEquals(workspace, Workspace)) await workspace.LoadAsync();
        return receipt;
    }

    private async System.Threading.Tasks.Task<long?> TrashTaskCoreAsync(Guid id, long version, CancellationToken cancellationToken)
    {
        IsMutationBusy = true;
        try
        {
            if (InlineSeries != null && Items.FirstOrDefault(row => row.Id == id)?.Source is { RecurrenceSeriesId: not null } task)
            {
                var moved = await InlineSeries.TrashSeriesAsync(task, cancellationToken);
                if (!moved.HasValue) return null;
                if (moved.Value)
                {
                    SelectedItem = null;
                    Items = Items.Where(row => row.Id != id).ToArray();
                    await RefreshAsync(cancellationToken);
                    return version + 1;
                }
            }
            var result = await _client.TrashTaskAsync(id, version, cancellationToken);
            if (result is DesktopTaskWriteResult<DesktopTaskDto>.Succeeded saved && saved.Value.Id == id)
            {
                await Controls.QuickDeleteButton.AnimateConfirmedRemovalAsync();
                if (SelectedItem?.Id == id) SelectedItem = null;
                Items = Items.Where(row => row.Id != id).ToArray();
                return saved.Version;
            }
            ScreenMessage = result switch
            {
                DesktopTaskWriteResult<DesktopTaskDto>.VersionConflict => "Задача изменилась. Обновите список.",
                DesktopTaskWriteResult<DesktopTaskDto>.Forbidden => "Нет права удалить задачу.",
                DesktopTaskWriteResult<DesktopTaskDto>.NotFound => "Задача уже удалена или недоступна.",
                _ => "Не удалось подтвердить удаление. Проверьте подключение и обновите список."
            };
            return null;
        }
        finally { IsMutationBusy = false; }
    }

    public async System.Threading.Tasks.Task<bool> RestoreTrashedTaskAsync(Guid id, long version, CancellationToken cancellationToken = default)
    {
        var result = await _client.RestoreTrashedTaskAsync(id, version, cancellationToken).ConfigureAwait(true);
        if (result is not DesktopTaskWriteResult<DesktopTaskDto>.Succeeded)
        {
            ScreenMessage = "Не удалось восстановить задачу. Она остаётся в корзине.";
            return false;
        }
        await RefreshCommand.ExecuteAsync(null, cancellationToken);
        return true;
    }
    public bool CanStart => SelectedItem?.Source.Status == DesktopTaskStatus.New
        && CanTransitionTo(DesktopTaskStatus.InProgress);
    public bool CanReturnForRework => SelectedItem?.Source.Status == DesktopTaskStatus.Review
        && CanTransitionTo(DesktopTaskStatus.InProgress);
    public bool CanSubmitForReview => CanTransitionTo(DesktopTaskStatus.Review);
    public bool CanComplete => CanTransitionTo(DesktopTaskStatus.Completed);
    public bool CanCancel => CanTransitionTo(DesktopTaskStatus.Cancelled);

    public DesktopTaskStatus? PendingTransition
    {
        get => _pendingTransition;
        private set
        {
            if (SetProperty(ref _pendingTransition, value))
            {
                OnPropertyChanged(nameof(IsTransitionConfirmationVisible));
                OnPropertyChanged(nameof(PendingTransitionText));
                OnPropertyChanged(nameof(IsReturnForReworkConfirmation));
                OnPropertyChanged(nameof(ShowTransitionReason));
                OnPropertyChanged(nameof(TransitionConfirmationLabel));
                NotifyMutationState();
            }
        }
    }

    public bool IsTransitionConfirmationVisible => PendingTransition.HasValue;
    public bool IsReturnForReworkConfirmation => PendingTransition == DesktopTaskStatus.InProgress
        && SelectedItem?.Source.Status == DesktopTaskStatus.Review;
    public bool ShowTransitionReason => !IsReturnForReworkConfirmation;
    public string TransitionConfirmationLabel => IsMutationBusy ? "Сохранение…"
        : IsReturnForReworkConfirmation ? "Вернуть" : "Подтвердить";
    public string PendingTransitionText => PendingTransition switch
    {
        DesktopTaskStatus.InProgress when IsReturnForReworkConfirmation => "Вернуть задачу на доработку?",
        DesktopTaskStatus.InProgress => "Начать задачу?",
        DesktopTaskStatus.Review => "Отправить задачу на проверку?",
        DesktopTaskStatus.Completed => "Завершить задачу? Это терминальное действие.",
        DesktopTaskStatus.Cancelled => "Отменить задачу? Это терминальное действие.",
        _ => string.Empty,
    };

    public string TransitionReason
    {
        get => _transitionReason;
        set
        {
            if (_pendingTransitionCommand is not null)
            {
                return;
            }
            if (SetProperty(ref _transitionReason, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(TransitionReasonError));
                ConfirmTransitionCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? TransitionReasonError => TransitionReason.Length > 2000
        ? "Причина не должна превышать 2000 символов."
        : null;

    public string? Announcement
    {
        get => _announcement;
        private set
        {
            _savedTaskId = null;
            _savedTaskOpened = false;
            _showCreateSuccess = false;
            _savedCreateContext = null;
            SetProperty(ref _announcement, value);
            NotifySavedTask();
        }
    }
    public bool ShowCreateSuccess => _showCreateSuccess;
    public bool ShowSavedTaskAction => _savedTaskId.HasValue && !_savedTaskOpened && _capabilities.Contains("Task.Read")
        && (ShowCreateSuccess || SelectedItem?.Id != _savedTaskId);
    public bool SavedTaskHiddenByFilters => ShowCreateSuccess && HasActiveFilters && _savedTaskId is { } id
        && Items.All(row => row.Id != id);

    private void NotifySavedTask()
    {
        OnPropertyChanged(nameof(ShowCreateSuccess));
        OnPropertyChanged(nameof(ShowSavedTaskAction));
        OnPropertyChanged(nameof(SavedTaskHiddenByFilters));
        OpenSavedTaskCommand.RaiseCanExecuteChanged();
        CreateAnotherTaskCommand.RaiseCanExecuteChanged();
    }

    public AsyncCommand LoadOptionsCommand { get; }

    private async System.Threading.Tasks.Task LoadEditorOptionsAsync(CancellationToken token)
    {
        var editor = Editor;
        if (editor is null || _client is not IDesktopTaskWorkspaceClient client) return;
        if (_client is IDesktopDeadlineSettingsClient settingsClient && await settingsClient.GetDeadlineSettingsAsync(token) is { } settings) editor.SetReminderDefaults(settings);
        if (Editor != editor) return;
        editor.Card.CanAssign = _capabilities.Contains("Task.Assign");
        editor.Card.CanWatch = _capabilities.Contains("Task.Watch");
        var options = await client.GetOptionsAsync(editor.Card.Search, token);
        if (Editor != editor) return;
        if (options.Succeeded) editor.Card.SetOptions(options.Body!); else editor.Card.Message = options.Error;
    }

    public TaskWorkspaceViewModel? Workspace { get; private set; }

    public TaskDetailsViewModel? SelectedDetails
    {
        get => _selectedDetails;
        private set
        {
            if (Workspace is not null)
            {
                Workspace.PropertyChanged -= OnWorkspaceChanged;
                Workspace.Documents?.Dispose();
            }
            var previousWorkspace = SelectedDetails?.Id == value?.Id ? Workspace : null;
            SetProperty(ref _selectedDetails, value);
            Workspace = value is not null && _client is IDesktopTaskWorkspaceClient client
                ? new TaskWorkspaceViewModel(_client, client, value.Source, _capabilities,
                    task => { if (IsActive && SelectedDetails?.Id == task.Id) ApplyServerTask(task); },
                    _activationCancellation?.Token ?? CancellationToken.None, _taskDocuments) : null;
            if (previousWorkspace is not null) Workspace?.CopyDrafts(previousWorkspace);
            if (Workspace is not null) Workspace.PropertyChanged += OnWorkspaceChanged;
            Workspace?.UpdateAccess(_capabilities, _sessionAllowsWrites && _networkAvailable);
            OnPropertyChanged(nameof(Workspace));
            if (Workspace is not null) _ = Workspace.LoadAsync();
        }
    }

    public TasksScreenState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(IsInitialLoading));
                OnPropertyChanged(nameof(IsRefreshing));
                OnPropertyChanged(nameof(IsEmptyState));
                OnPropertyChanged(nameof(IsFailureState));
                OnPropertyChanged(nameof(IsFilteredEmpty));
                OnPropertyChanged(nameof(ShowBlockingState));
                OnPropertyChanged(nameof(ShowInlineMessage));
                OnPropertyChanged(nameof(StateTitle));
                OnPropertyChanged(nameof(StateIconKey));
                OnPropertyChanged(nameof(DisplayedCountText));
                OnPropertyChanged(nameof(LoadedTaskCountText));
                RaiseCommandStateChanged();
                NotifyMutationState();
            }
        }
    }

    public TaskDetailsState DetailsState
    {
        get => _detailsState;
        private set { if (SetProperty(ref _detailsState, value)) NotifyMutationState(); }
    }

    public string? ScreenMessage
    {
        get => _screenMessage;
        private set
        {
            if (SetProperty(ref _screenMessage, value))
            {
                OnPropertyChanged(nameof(ShowInlineMessage));
            }
        }
    }

    public string DetailMessage
    {
        get => _detailMessage;
        private set => SetProperty(ref _detailMessage, value);
    }

    public bool IsActive
    {
        get => _isActive;
        private set
        {
            if (SetProperty(ref _isActive, value))
            {
                RaiseCommandStateChanged();
                NotifyMutationState();
            }
        }
    }

    public bool IsBusy => State is TasksScreenState.InitialLoading
        or TasksScreenState.Refreshing
        or TasksScreenState.LoadingNextPage;

    public bool HasItems => Items.Count > 0;

    public bool HasNextPage => !string.IsNullOrWhiteSpace(_nextCursor);

    public bool IsInitialLoading => State == TasksScreenState.InitialLoading;

    public bool IsRefreshing => State is TasksScreenState.Refreshing or TasksScreenState.LoadingNextPage;

    public bool IsEmptyState => State == TasksScreenState.Empty;

    public bool IsFailureState => State is TasksScreenState.Error
        or TasksScreenState.Forbidden
        or TasksScreenState.InvalidCursor
        or TasksScreenState.SessionEnded
        or TasksScreenState.Cancelled;

    public bool ShowBlockingState => !HasItems && (IsEmptyState || IsFailureState);

    public bool ShowInlineMessage => HasItems && !string.IsNullOrWhiteSpace(ScreenMessage);

    public string StateTitle => State switch
    {
        TasksScreenState.Empty => "Активных задач нет",
        TasksScreenState.Forbidden => "Нет доступа к задачам",
        TasksScreenState.SessionEnded => "Сессия завершена",
        TasksScreenState.InvalidCursor => "Список задач изменился",
        TasksScreenState.Cancelled => "Загрузка отменена",
        _ => "Не удалось загрузить задачи",
    };

    public string StateIconKey => State == TasksScreenState.Empty
        ? "Task.Icon.Tasks"
        : "Task.Icon.Error";

    public string LoadedTaskCountText => State == TasksScreenState.InvalidCursor
        ? $"Показано {Items.Count} из {_allTasks.Count} загруженных · результат неполный"
        : $"Показано {Items.Count} из {_allTasks.Count} загруженных";

    public string DisplayedCountText => State == TasksScreenState.InvalidCursor
        ? $"Найдено среди загруженных задач: {Items.Count} из {_allTasks.Count}. Результат неполный — обновите список."
        : HasNextPage
        ? $"Найдено среди загруженных задач: {Items.Count} из {_allTasks.Count}. Есть ещё задачи — нажмите «Загрузить ещё» или «Обновить»."
        : $"Показано {Items.Count} из {_allTasks.Count}";

    public bool HasSuccessfulRefresh => _lastSuccessfulRefreshAt.HasValue;

    public string LastSuccessfulRefreshText => _lastSuccessfulRefreshAt.HasValue
        ? $"Последнее обновление: {_lastSuccessfulRefreshAt.Value.ToLocalTime():g}"
        : "Данные ещё не обновлялись";

    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand OpenSavedTaskCommand { get; }
    public AsyncCommand CreateAnotherTaskCommand { get; }

    public AsyncCommand LoadMoreCommand { get; }
    public AsyncCommand NewTaskCommand { get; }
    public AsyncCommand EditTaskCommand { get; }
    public AsyncCommand SaveEditorCommand { get; }
    public AsyncCommand CancelEditorCommand { get; }
    public AsyncCommand DiscardEditorCommand { get; }
    public AsyncCommand ContinueEditingCommand { get; }
    public AsyncCommand ReloadConflictCommand { get; }
    public AsyncCommand TransitionCommand { get; }
    public AsyncCommand ConfirmTransitionCommand { get; }
    public AsyncCommand CancelTransitionCommand { get; }
    public AsyncCommand ResetFiltersCommand { get; }
    public AsyncCommand SaveMyViewCommand { get; }
    public AsyncCommand ApplyMyViewCommand { get; }
    public AsyncCommand DeleteMyViewCommand { get; }
    public bool HasMyView => _viewState?.TaskListView("corporate") is not null;

    internal void AttachViewState(Infrastructure.ViewStateStore viewState)
    {
        _viewState = viewState;
        _ = RefreshSavedViewAvailabilityAsync(viewState);
        NotifyMyViewChanged();
    }

    private async global::System.Threading.Tasks.Task RefreshSavedViewAvailabilityAsync(Infrastructure.ViewStateStore viewState)
    {
        await viewState.Ready;
        if (!ReferenceEquals(_viewState, viewState)) return;
        NotifyMyViewChanged();
    }

    private void NotifyMyViewChanged()
    {
        OnPropertyChanged(nameof(HasMyView));
        SaveMyViewCommand.RaiseCanExecuteChanged();
        ApplyMyViewCommand.RaiseCanExecuteChanged();
        DeleteMyViewCommand.RaiseCanExecuteChanged();
    }

    private void SaveMyView()
    {
        _viewState?.SetTaskListView("corporate", new((int?)SelectedStatusFilter, SelectedProjectFilter.ProjectId,
            (int?)SelectedPriorityFilter, SelectedDeadlineFilter.ToString(), SelectedSortOrder.ToString(),
            WithoutProject: !SelectedProjectFilter.IsAll && SelectedProjectFilter.ProjectId is null));
        NotifyMyViewChanged();
    }

    private void ApplyMyView()
    {
        var saved = _viewState?.TaskListView("corporate");
        if (saved is null) return;
        _selectedStatusFilter = saved.Status is { } status && Enum.IsDefined((DesktopTaskStatus)status) ? (DesktopTaskStatus)status : null;
        _selectedPriorityFilter = saved.Priority is { } priority && Enum.IsDefined((DesktopTaskPriority)priority) ? (DesktopTaskPriority)priority : null;
        _selectedDeadlineFilter = Enum.TryParse<TaskDeadlineFilter>(saved.Deadline, out var deadline) && Enum.IsDefined(deadline) ? deadline : TaskDeadlineFilter.All;
        _selectedSortOrder = Enum.TryParse<TaskSortOrder>(saved.Sort, out var sort) && Enum.IsDefined(sort) ? sort : TaskSortOrder.UpdatedNewest;
        _selectedProjectFilter = ProjectFilters.FirstOrDefault(item => item.ProjectId == saved.ProjectId && item.IsAll == (saved.ProjectId is null && !saved.WithoutProject)) ?? TaskProjectFilter.AllProjects;
        foreach (var name in new[] { nameof(SelectedStatusFilter), nameof(SelectedPriorityFilter), nameof(SelectedDeadlineFilter), nameof(SelectedSortOrder), nameof(SelectedProjectFilter) }) OnPropertyChanged(name);
        ApplyLocalFilters();
    }

    internal void UpdateCapabilities(IEnumerable<string>? capabilities)
    {
        ThrowIfDisposed();
        _capabilities.Clear();
        foreach (var capability in capabilities ?? [])
        {
            _capabilities.Add(capability);
        }

        _writePermissionChanged = false;
        if (Editor is not null && !HasCapabilityForEditor(Editor))
        {
            Editor.SetStatus("Права изменились. Данные формы сохранены, но запись сейчас недоступна.");
        }

        if (PendingTransition.HasValue && !_capabilities.Contains("Task.ChangeStatus"))
        {
            ClearTransition();
            ScreenMessage = "Право на изменение статуса было отозвано. Подтверждение отменено.";
        }

        Workspace?.UpdateAccess(_capabilities, _sessionAllowsWrites && _networkAvailable, refreshDocuments: true);
        if (Editor is not null) { Editor.Card.CanAssign = _capabilities.Contains("Task.Assign"); Editor.Card.CanWatch = _capabilities.Contains("Task.Watch"); }
        NotifyMutationState();
    }

    internal void UpdateSessionState(bool allowsWrites)
    {
        ThrowIfDisposed();
        if (_sessionAllowsWrites == allowsWrites)
        {
            return;
        }

        _sessionAllowsWrites = allowsWrites;
        Workspace?.UpdateAccess(_capabilities, allowsWrites && _networkAvailable, refreshDocuments: true);
        if (!allowsWrites)
        {
            Interlocked.Increment(ref _mutationGeneration);
            _mutationCancellation?.Cancel();
            if (Editor is not null)
            {
                Editor.SetStatus("Сессия не допускает запись. Данные формы сохранены.");
            }

            if (PendingTransition.HasValue)
            {
                ClearTransition();
                ScreenMessage = "Сессия завершена. Подтверждение изменения статуса отменено.";
            }
        }

        NotifyMutationState();
    }

    internal void UpdateConnectivity(bool available)
    {
        ThrowIfDisposed();
        if (_networkAvailable == available) return;
        _networkAvailable = available;
        Workspace?.UpdateAccess(_capabilities, _sessionAllowsWrites && available, refreshDocuments: true);
        if (!available)
        {
            Interlocked.Increment(ref _mutationGeneration);
            _mutationCancellation?.Cancel();
            if (Editor is not null)
            {
                Editor.SetStatus("Сервер недоступен. Черновик сохранён в форме и не будет отправлен автоматически.");
            }
            // Preserve an uncertain command for an explicit retry with the same key/version.
            // Reconnection never sends it automatically.
            if (PendingTransition.HasValue)
            {
                ScreenMessage = "Сервер недоступен. Смена статуса не подтверждена; повторите после подключения.";
                Announcement = ScreenMessage;
            }
        }
        NotifyMutationState();
    }

    private global::System.Threading.Tasks.Task _initialLoadTask = global::System.Threading.Tasks.Task.CompletedTask;

    public async global::System.Threading.Tasks.Task ActivateAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (IsActive)
        {
            await _initialLoadTask.WaitAsync(cancellationToken).ConfigureAwait(true);
            return;
        }

        var generation = Interlocked.Increment(ref _activationGeneration);
        _activationCancellation = new CancellationTokenSource();
        IsActive = true;
        if (_hasLoaded)
        {
            SetLoadedState();
            return;
        }

        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _activationCancellation.Token);
        _initialLoadTask = FetchFirstPageAsync(true, generation, linkedCancellation.Token);
        await _initialLoadTask.ConfigureAwait(true);
    }

    public async global::System.Threading.Tasks.Task OpenByIdAsync(Guid id, bool keepFiltersIfVisible = false)
    {
        if (!IsActive || !_sessionAllowsWrites || !_capabilities.Contains("Task.Read")) return;
        if (Editor is not null)
        {
            ScreenMessage = "Сначала сохраните или закройте открытую форму задачи.";
            return;
        }
        using var cancellation = CreateActivationLink(CancellationToken.None);
        var entered = false;
        try
        {
            await _requestGate.WaitAsync(cancellation.Token).ConfigureAwait(true);
            entered = true;
            var result = await _client.GetTaskByIdAsync(id, cancellation.Token).ConfigureAwait(true);
            if (!IsActive || cancellation.IsCancellationRequested || !_sessionAllowsWrites || !_capabilities.Contains("Task.Read")) return;
            if (result is DesktopTasksApiResult<DesktopTaskDto>.Succeeded success)
            {
                _allTasks = _allTasks.Where(task => task.Id != id).Append(success.Value).ToArray();
                if (!keepFiltersIfVisible || Items.All(item => item.Id != id)) ResetFilters();
                UpdateProjectFilters();
                ApplyFilters(id);
                SetLoadedState();
            }
            else if (result is DesktopTasksApiResult<DesktopTaskDto>.AuthenticationFailure or DesktopTasksApiResult<DesktopTaskDto>.Forbidden)
            {
                ClearTaskData();
                State = result is DesktopTasksApiResult<DesktopTaskDto>.AuthenticationFailure
                    ? TasksScreenState.SessionEnded : TasksScreenState.Forbidden;
                ScreenMessage = "Нет доступа к задаче. Проверьте права и рабочую сессию.";
            }
            else
                ScreenMessage = "Не удалось открыть задачу. Обновите список и повторите попытку.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception)
        {
            if (IsActive) ScreenMessage = "Сервер задач недоступен. Повторите попытку.";
        }
        finally { if (entered) _requestGate.Release(); }
    }

    public void Activate() => _ = ActivateAsync();

    public void Deactivate()
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        ResetCompletionFeedback();
        Interlocked.Increment(ref _activationGeneration);
        _activationCancellation?.Cancel();
        _activationCancellation?.Dispose();
        _activationCancellation = null;
        _initialLoadTask = global::System.Threading.Tasks.Task.CompletedTask;
        CancelDetailsLoad();
        Interlocked.Increment(ref _mutationGeneration);
        _mutationCancellation?.Cancel();
        State = TasksScreenState.Inactive;
        ScreenMessage = null;
        NotifyMutationState();
    }

    public async global::System.Threading.Tasks.Task<bool> RefreshAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsActive)
        {
            return false;
        }

        return await FetchFirstPageAsync(
            false,
            Volatile.Read(ref _activationGeneration),
            cancellationToken).ConfigureAwait(true);
    }

    public async global::System.Threading.Tasks.Task<bool> LoadNextPageAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsActive || !HasNextPage || !await _requestGate.WaitAsync(0, cancellationToken).ConfigureAwait(true))
        {
            return false;
        }

        using var linkedCancellation = CreateActivationLink(cancellationToken);
        try
        {
            State = TasksScreenState.LoadingNextPage;
            ScreenMessage = "Загружаем следующую страницу…";
            var result = await _client.GetTasksAsync(_nextCursor, linkedCancellation.Token).ConfigureAwait(true);
            if (!IsActive)
            {
                return true;
            }

            if (result is DesktopTasksApiResult<DesktopTaskPage>.Succeeded success)
            {
                var selectedId = SelectedItem?.Id;
                _allTasks = DeduplicateTasks(_allTasks.Concat(success.Value.Items));
                UpdateProjectFilters();
                ApplyFilters(selectedId);
                SetNextCursor(success.Value.NextCursor);
                RecordSuccessfulRefresh();
                SetLoadedState();
            }
            else
            {
                ApplyPageFailure(result, preserveItems: true);
            }

            return true;
        }
        catch (OperationCanceledException) when (linkedCancellation.IsCancellationRequested)
        {
            ApplyCancellationState();
            return true;
        }
        catch (Exception)
        {
            if (IsActive)
            {
                State = TasksScreenState.Error;
                ScreenMessage = HasItems
                    ? "Не удалось загрузить следующую страницу. Показан ранее загруженный список."
                    : "Сервер задач недоступен или вернул некорректный ответ. Повторите попытку.";
            }

            return true;
        }
        finally
        {
            _requestGate.Release();
            RaiseCommandStateChanged();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Deactivate();
        RefreshCommand.Dispose();
        OpenSavedTaskCommand.Dispose();
        CreateAnotherTaskCommand.Dispose();
        LoadMoreCommand.Dispose();
        OpenRowCommand.Dispose(); AddSubtaskCommand.Dispose();
        NewTaskCommand.Dispose();
        CreateSimilarTaskCommand.Dispose();
        EditTaskCommand.Dispose();
        SaveEditorCommand.Dispose();
        CancelEditorCommand.Dispose();
        DiscardEditorCommand.Dispose();
        ContinueEditingCommand.Dispose();
        ReloadConflictCommand.Dispose();
        TransitionCommand.Dispose();
        ConfirmTransitionCommand.Dispose();
        CancelTransitionCommand.Dispose();
        ResetFiltersCommand.Dispose();
        SaveMyViewCommand.Dispose();
        ApplyMyViewCommand.Dispose();
        DeleteMyViewCommand.Dispose();
        _mutationCancellation?.Dispose();
    }

    private async global::System.Threading.Tasks.Task<bool> FetchFirstPageAsync(
        bool initial,
        long activationGeneration,
        CancellationToken cancellationToken)
    {
        try
        {
            if (initial)
            {
                await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(true);
            }
            else if (!await _requestGate.WaitAsync(0, cancellationToken).ConfigureAwait(true))
            {
                return false;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return true;
        }

        using var linkedCancellation = CreateActivationLink(cancellationToken);
        try
        {
            State = initial ? TasksScreenState.InitialLoading : TasksScreenState.Refreshing;
            ScreenMessage = initial ? "Загружаем задачи…" : "Обновляем список задач…";
            var result = await _client.GetTasksAsync(null, linkedCancellation.Token).ConfigureAwait(true);
            if (!IsCurrentActivation(activationGeneration))
            {
                return true;
            }

            if (result is DesktopTasksApiResult<DesktopTaskPage>.Succeeded success)
            {
                var selectedId = SelectedItem?.Id;
                _displayLookup = await LoadDisplayLookupAsync(linkedCancellation.Token).ConfigureAwait(true);
                _allTasks = DeduplicateTasks(success.Value.Items);
                UpdateProjectFilters();
                ApplyFilters(selectedId);
                SetNextCursor(success.Value.NextCursor);
                _hasLoaded = true;
                OnPropertyChanged(nameof(IsFilteredEmpty));
                RecordSuccessfulRefresh();
                SetLoadedState();
            }
            else
            {
                ApplyPageFailure(result, preserveItems: !initial);
            }

            return true;
        }
        catch (OperationCanceledException) when (linkedCancellation.IsCancellationRequested)
        {
            if (IsCurrentActivation(activationGeneration))
            {
                ApplyCancellationState();
            }

            return true;
        }
        catch (Exception)
        {
            if (IsCurrentActivation(activationGeneration))
            {
                State = TasksScreenState.Error;
                ScreenMessage = HasItems
                    ? "Не удалось обновить данные. Показан ранее загруженный список."
                    : "Сервер задач недоступен или вернул некорректный ответ. Повторите попытку.";
            }

            return true;
        }
        finally
        {
            _requestGate.Release();
            RaiseCommandStateChanged();
        }
    }

    private bool IsCurrentActivation(long generation) =>
        IsActive && generation == Volatile.Read(ref _activationGeneration);

    private void ApplyPageFailure(DesktopTasksApiResult<DesktopTaskPage> result, bool preserveItems)
    {
        if (!preserveItems)
        {
            ClearTaskData();
        }

        switch (result)
        {
            case DesktopTasksApiResult<DesktopTaskPage>.AuthenticationFailure:
                ClearTaskData();
                State = TasksScreenState.SessionEnded;
                ScreenMessage = "Сессия завершена. Выполните вход снова.";
                break;
            case DesktopTasksApiResult<DesktopTaskPage>.Forbidden:
                ClearTaskData();
                State = TasksScreenState.Forbidden;
                ScreenMessage = "Недостаточно прав для просмотра задач.";
                break;
            case DesktopTasksApiResult<DesktopTaskPage>.InvalidCursor:
                SetNextCursor(null);
                State = TasksScreenState.InvalidCursor;
                ScreenMessage = "Список изменился. Нажмите «Обновить», чтобы загрузить первую страницу.";
                break;
            default:
                State = TasksScreenState.Error;
                ScreenMessage = HasItems
                    ? "Не удалось обновить данные. Показан ранее загруженный список."
                    : "Сервер задач недоступен или вернул некорректный ответ. Повторите попытку.";
                break;
        }
    }

    private System.Threading.Tasks.Task _detailsLoadTask = System.Threading.Tasks.Task.CompletedTask;
    private void BeginLoadDetails(TaskItemViewModel? item)
    {
        CancelDetailsLoad();
        SelectedDetails = null;
        if (item is null || !IsActive)
        {
            DetailsState = TaskDetailsState.None;
            DetailMessage = "Выберите задачу в списке.";
            return;
        }

        var generation = Interlocked.Increment(ref _detailGeneration);
        _detailCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _activationCancellation?.Token ?? CancellationToken.None);
        DetailsState = TaskDetailsState.Loading;
        DetailMessage = "Загружаем карточку задачи…";
        _detailsLoadTask = LoadDetailsAsync(item.Id, generation, _detailCancellation.Token);
    }

    private async global::System.Threading.Tasks.Task LoadDetailsAsync(
        Guid id,
        long generation,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _client.GetTaskByIdAsync(id, cancellationToken).ConfigureAwait(true);
            if (!IsActive || generation != Volatile.Read(ref _detailGeneration) || SelectedItem?.Id != id)
            {
                return;
            }

            switch (result)
            {
                case DesktopTasksApiResult<DesktopTaskDto>.Succeeded success:
                    SelectedDetails = new TaskDetailsViewModel(success.Value, _displayLookup);
                    DetailsState = TaskDetailsState.Loaded;
                    DetailMessage = string.Empty;
                    break;
                case DesktopTasksApiResult<DesktopTaskDto>.NotFound:
                    SelectedDetails = null;
                    DetailsState = TaskDetailsState.NotFound;
                    DetailMessage = "Задача больше не существует или недоступна. Обновите список.";
                    break;
                case DesktopTasksApiResult<DesktopTaskDto>.AuthenticationFailure:
                    ClearTaskData();
                    State = TasksScreenState.SessionEnded;
                    ScreenMessage = "Сессия завершена. Выполните вход снова.";
                    break;
                case DesktopTasksApiResult<DesktopTaskDto>.Forbidden:
                    ClearTaskData();
                    State = TasksScreenState.Forbidden;
                    ScreenMessage = "Недостаточно прав для просмотра задач.";
                    break;
                default:
                    SelectedDetails = null;
                    DetailsState = TaskDetailsState.Error;
                    DetailMessage = "Не удалось загрузить карточку задачи.";
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (IsActive && generation == Volatile.Read(ref _detailGeneration))
            {
                DetailsState = TaskDetailsState.None;
                DetailMessage = "Загрузка карточки отменена.";
            }
        }
        catch (Exception)
        {
            if (IsActive && generation == Volatile.Read(ref _detailGeneration))
            {
                SelectedDetails = null;
                DetailsState = TaskDetailsState.Error;
                DetailMessage = "Не удалось загрузить карточку задачи.";
            }
        }
    }

    private async global::System.Threading.Tasks.Task OpenNewDraftAsync(Action<TaskEditorViewModel>? context, CancellationToken token)
    {
        if (!CanOpenCreateEditor) return;
        CloseEditor();
        var editor = new TaskEditorViewModel(TaskEditorMode.Create);
        context?.Invoke(editor);
        _createContext = context;
        Editor = editor;
        Announcement = "Открыта форма создания задачи.";
        await LoadEditorOptionsAsync(token);
    }

    public AsyncCommand CreateSimilarTaskCommand { get; }

    private async System.Threading.Tasks.Task OpenSimilarEditorAsync(object? parameter, CancellationToken token)
    {
        if (!CanCreateSimilar || SelectedItem is not { } selected) return;
        var generation = Volatile.Read(ref _activationGeneration);
        using var cancellation = CreateActivationLink(token);
        IsMutationBusy = true;
        try
        {
            // Re-read before copying: the visible card may have lost access since it was loaded.
            var result = await _client.GetTaskByIdAsync(selected.Id, cancellation.Token);
            if (!IsCurrentActivation(generation) || cancellation.IsCancellationRequested || !CanCreate || !_capabilities.Contains("Task.Read") || SelectedItem?.Id != selected.Id || HasEditor) return;
            if (result is not DesktopTasksApiResult<DesktopTaskDto>.Succeeded source)
            {
                SelectedDetails = null;
                DetailsState = TaskDetailsState.Error;
                DetailMessage = "Не удалось прочитать исходную задачу. Обновите карточку и проверьте доступ.";
                return;
            }
            var options = _client is IDesktopTaskWorkspaceClient workspace
                ? await workspace.GetOptionsAsync(string.Empty, cancellation.Token) : null;
            if (!IsCurrentActivation(generation) || cancellation.IsCancellationRequested || !CanCreate || !_capabilities.Contains("Task.Read") || SelectedItem?.Id != selected.Id || HasEditor) return;
            Editor = TaskEditorViewModel.FromSimilar(source.Value, options is { Succeeded: true } ? options.Body : null,
                _capabilities.Contains("Task.Assign"), _capabilities.Contains("Task.Watch"));
            Announcement = "Открыта форма создания похожей задачи. Проверьте данные перед сохранением.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception) { DetailMessage = "Не удалось подготовить форму. Обновите карточку и повторите действие."; }
        finally { IsMutationBusy = false; }
    }

    private void OpenEditEditor()
    {
        if (!CanEdit || !CanOpenTaskAction || SelectedItem is null) return;
        CloseEditor();
        Editor = new TaskEditorViewModel(TaskEditorMode.Edit, SelectedDetails?.Id == SelectedItem.Id ? SelectedDetails.Source : SelectedItem.Source);
        Announcement = "Открыта форма изменения задачи.";
    }

    private void RequestCloseEditor()
    {
        if (Editor is null || IsMutationBusy) return;
        if (Editor.HasUnsavedChanges)
        {
            Editor.ShowDiscardConfirmation(true);
            Announcement = "Есть несохранённые изменения. Подтвердите закрытие формы.";
            return;
        }

        CloseEditor();
    }

    private void CloseEditor()
    {
        Interlocked.Increment(ref _mutationGeneration);
        _mutationCancellation?.Cancel();
        _mutationCancellation?.Dispose();
        _mutationCancellation = null;
        _pendingEditorCommand = null;
        _pendingEditorRevision = -1;
        _createContext = null;
        Editor = null;
    }

    private async global::System.Threading.Tasks.Task SaveEditorAsync(CancellationToken cancellationToken)
    {
        var editor = Editor;
        if (!CanSaveEditor || editor is null
            || !await _mutationGate.WaitAsync(0, cancellationToken).ConfigureAwait(true))
        {
            if (editor is not null && !HasCapabilityForEditor(editor))
            {
                editor.SetStatus("Недостаточно прав для сохранения. Данные формы сохранены.");
            }
            return;
        }

        object? command;
        try
        {
            command = GetOrCreateEditorCommand(editor);
        }
        catch (ArgumentException)
        {
            editor.SetStatus("Проверьте заполненные поля.");
            _mutationGate.Release();
            return;
        }

        if (command is null)
        {
            _mutationGate.Release();
            return;
        }

        var generation = Interlocked.Increment(ref _mutationGeneration);
        _mutationCancellation?.Dispose();
        _mutationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _activationCancellation?.Token ?? CancellationToken.None);
        IsMutationBusy = true;
        try
        {
            DesktopTaskWriteResult<DesktopTaskDto> result = InlineSeries != null && (editor.Repeat.Index > 0 || editor.SourceTask?.RecurrenceSeriesId != null)
                ? await InlineSeries.SaveInlineAsync(editor, editor.SourceTask, command as DesktopCreateTaskCommand,
                    command as DesktopPatchTaskCommand, _mutationCancellation.Token)
                : command switch
                {
                    DesktopCreateTaskCommand create => await _client.CreateTaskAsync(
                        create, _mutationCancellation.Token).ConfigureAwait(true),
                    DesktopPatchTaskCommand patch => await _client.PatchTaskAsync(
                        patch, _mutationCancellation.Token).ConfigureAwait(true),
                    _ => throw new InvalidOperationException("Unsupported editor command."),
                };

            if (!IsCurrentMutation(generation, editor)) return;
            HandleEditorResult(editor, result, generation);
            if (editor.SavedWithoutSeries) ScreenMessage = "Задача сохранена однократно. Не удалось добавить повторения. Проверьте права и откройте задачу снова.";
        }
        catch (OperationCanceledException) when (_mutationCancellation.IsCancellationRequested)
        {
            if (IsCurrentMutation(generation, editor))
            {
                editor.SetStatus("Сохранение отменено. Данные формы сохранены.");
            }
        }
        catch (Exception)
        {
            if (IsCurrentMutation(generation, editor))
            {
                editor.SetStatus("Сервер недоступен. Данные формы сохранены; повторите попытку.");
            }
        }
        finally
        {
            IsMutationBusy = false;
            _mutationGate.Release();
        }
    }

    private object? GetOrCreateEditorCommand(TaskEditorViewModel editor)
    {
        if (_pendingEditorCommand is not null && _pendingEditorRevision == editor.Revision)
        {
            return _pendingEditorCommand;
        }

        _pendingEditorCommand = editor.Mode == TaskEditorMode.Create
            ? editor.BuildCreateCommand()
            : editor.BuildPatchCommand();
        _pendingEditorRevision = editor.Revision;
        return _pendingEditorCommand;
    }

    private void HandleEditorResult(
        TaskEditorViewModel editor,
        DesktopTaskWriteResult<DesktopTaskDto> result,
        long generation)
    {
        switch (result)
        {
            case DesktopTaskWriteResult<DesktopTaskDto>.Succeeded success:
                ApplyServerTask(success.Value);
                _pendingEditorCommand = null;
                Announcement = editor.Mode == TaskEditorMode.Create
                    ? $"Задача «{success.Value.Title}» создана в разделе «Задачи»."
                    : "Изменения сохранены. Задача доступна в разделе «Задачи».";
                _savedTaskId = success.Value.Id;
                _showCreateSuccess = editor.Mode == TaskEditorMode.Create;
                _savedCreateContext = _showCreateSuccess ? _createContext : null;
                _createContext = null;
                Editor = null;
                NotifySavedTask();
                break;
            case DesktopTaskWriteResult<DesktopTaskDto>.ValidationFailure validation:
                editor.ApplyServerValidation(validation.Message, validation.FieldErrors);
                _pendingEditorCommand = null;
                break;
            case DesktopTaskWriteResult<DesktopTaskDto>.VersionConflict:
                editor.SetConflict();
                _pendingEditorCommand = null;
                break;
            case DesktopTaskWriteResult<DesktopTaskDto>.RequestInProgress:
                editor.SetStatus("Сервер ещё обрабатывает эту команду. Повтор станет доступен через несколько секунд.");
                editor.SetRetryAvailable(false);
                _ = EnableEditorRetryAsync(editor, generation);
                break;
            case DesktopTaskWriteResult<DesktopTaskDto>.IdempotencyConflict:
                editor.SetStatus($"Предыдущая попытка уже обработана. Нажмите «{editor.SubmitText}» ещё раз для новой попытки.");
                _pendingEditorCommand = null;
                _pendingEditorRevision = -1;
                break;
            case DesktopTaskWriteResult<DesktopTaskDto>.Forbidden:
                _pendingEditorCommand = null;
                _writePermissionChanged = true;
                editor.SetStatus("Права изменились. Данные формы сохранены, но запись сейчас недоступна.");
                ScreenMessage = "Права на изменение задач были отозваны. Доступен только просмотр.";
                NotifyMutationState();
                break;
            case DesktopTaskWriteResult<DesktopTaskDto>.AuthenticationFailure:
                _pendingEditorCommand = null;
                State = TasksScreenState.SessionEnded;
                ScreenMessage = "Сессия завершена. Выполните вход снова.";
                editor.SetStatus("Сессия завершена. Данные формы не отправлены повторно.");
                break;
            case DesktopTaskWriteResult<DesktopTaskDto>.MalformedResponse:
            case DesktopTaskWriteResult<DesktopTaskDto>.ServerUnavailable:
                editor.SetStatus("Сервер недоступен. Данные формы сохранены; повторите попытку.");
                break;
            case DesktopTaskWriteResult<DesktopTaskDto>.NotFound:
                editor.SetStatus("Задача больше не существует или недоступна.");
                _pendingEditorCommand = null;
                break;
            default:
                editor.SetStatus("Сервер отклонил команду. Данные формы сохранены.");
                _pendingEditorCommand = null;
                break;
        }
    }

    private async global::System.Threading.Tasks.Task EnableEditorRetryAsync(
        TaskEditorViewModel editor,
        long generation)
    {
        try
        {
            await global::System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(true);
            if (IsCurrentMutation(generation, editor))
            {
                editor.SetRetryAvailable(true);
                editor.SetStatus("Команду можно безопасно повторить с тем же ключом.");
            }
        }
        catch (Exception)
        {
        }
    }

    private async global::System.Threading.Tasks.Task ReloadConflictAsync(CancellationToken cancellationToken)
    {
        var editor = Editor;
        if (editor?.SourceId is not Guid id || !editor.HasConflict) return;
        var result = await _client.GetTaskByIdAsync(id, cancellationToken).ConfigureAwait(true);
        if (!ReferenceEquals(Editor, editor)) return;
        if (result is DesktopTasksApiResult<DesktopTaskDto>.Succeeded success)
        {
            ApplyServerTask(success.Value);
            Editor = new TaskEditorViewModel(TaskEditorMode.Edit, success.Value);
            Editor.SetStatus("Загружена актуальная версия. Повторите изменение вручную.");
            Announcement = "Актуальная версия задачи загружена.";
        }
        else
        {
            editor.SetStatus("Не удалось загрузить актуальную версию. Повторите позже или закройте форму.");
        }
    }

    private void BeginTransition(object? parameter)
    {
        if (!TryReadStatus(parameter, out var status) || !CanTransitionTo(status)) return;
        PendingTransition = status;
        _pendingTransitionCommand = null;
        _transitionRetryAvailable = true;
        TransitionReason = string.Empty;
        Announcement = PendingTransitionText;
    }

    private async global::System.Threading.Tasks.Task ConfirmTransitionAsync(CancellationToken cancellationToken)
    {
        var selected = SelectedItem;
        var target = PendingTransition;
        if (selected is null || !target.HasValue || !CanConfirmTransition
            || !await _mutationGate.WaitAsync(0, cancellationToken).ConfigureAwait(true))
        {
            return;
        }

        var command = _pendingTransitionCommand ??= new DesktopTransitionTaskCommand(
            selected.Id,
            (SelectedDetails?.Id == selected.Id ? SelectedDetails.Source.Version : selected.Source.Version),
            target.Value,
            IsReturnForReworkConfirmation || string.IsNullOrWhiteSpace(TransitionReason) ? null : TransitionReason.Trim());
        var generation = Interlocked.Increment(ref _mutationGeneration);
        _mutationCancellation?.Dispose();
        _mutationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _activationCancellation?.Token ?? CancellationToken.None);
        IsMutationBusy = true;
        ScreenMessage = null;
        Announcement = "Смена статуса сохраняется на сервере…";
        try
        {
            var result = await _client.TransitionTaskAsync(command, _mutationCancellation.Token).ConfigureAwait(true);
            if (generation != Volatile.Read(ref _mutationGeneration) || SelectedItem?.Id != selected.Id) return;
            switch (result)
            {
                case DesktopTaskWriteResult<DesktopTaskDto>.Succeeded success:
                    var completion = target == DesktopTaskStatus.Completed
                        ? AcknowledgeCompletion(selected.Source, success.Value) : null;
                    ApplyServerTask(success.Value);
                    Announcement = $"Статус задачи изменён: {TaskItemViewModel.LocalizeStatus(success.Value.Status)}.";
                    ClearTransition();
                    if (completion is not null) _ = FinishCompletionAsync(completion);
                    break;
                case DesktopTaskWriteResult<DesktopTaskDto>.VersionConflict:
                    ClearTransition();
                    Editor = new TaskEditorViewModel(TaskEditorMode.Edit, selected.Source);
                    Editor.SetConflict();
                    ScreenMessage = "Задача уже изменена другим пользователем. Загрузите актуальную версию или закройте форму.";
                    break;
                case DesktopTaskWriteResult<DesktopTaskDto>.RequestInProgress:
                    ScreenMessage = "Сервер ещё обрабатывает смену статуса. Повторите подтверждение позже.";
                    _transitionRetryAvailable = false;
                    ConfirmTransitionCommand.RaiseCanExecuteChanged();
                    _ = EnableTransitionRetryAsync(generation, selected.Id);
                    break;
                case DesktopTaskWriteResult<DesktopTaskDto>.IdempotencyConflict:
                    ScreenMessage = "Ключ смены статуса уже использован. Подтвердите действие ещё раз для новой команды.";
                    _pendingTransitionCommand = null;
                    break;
                case DesktopTaskWriteResult<DesktopTaskDto>.Forbidden:
                    _writePermissionChanged = true;
                    ScreenMessage = "Права на изменение статуса были отозваны. Доступен только просмотр.";
                    ClearTransition();
                    NotifyMutationState();
                    break;
                case DesktopTaskWriteResult<DesktopTaskDto>.AuthenticationFailure:
                    ClearTransition();
                    State = TasksScreenState.SessionEnded;
                    ScreenMessage = "Сессия завершена. Выполните вход снова.";
                    break;
                case DesktopTaskWriteResult<DesktopTaskDto>.MalformedResponse:
                case DesktopTaskWriteResult<DesktopTaskDto>.ServerUnavailable:
                    ScreenMessage = "Сервер недоступен или ответ не подтверждён. Повторите смену статуса позже.";
                    break;
                case DesktopTaskWriteResult<DesktopTaskDto>.NotFound:
                    ClearTransition();
                    SelectedDetails = null;
                    DetailsState = TaskDetailsState.NotFound;
                    DetailMessage = ScreenMessage = "Задача удалена или недоступна. Обновите список.";
                    break;
                case DesktopTaskWriteResult<DesktopTaskDto>.InvalidTransition:
                    ClearTransition();
                    SelectedDetails = null;
                    DetailsState = TaskDetailsState.Error;
                    DetailMessage = ScreenMessage = "Состояние задачи изменилось. Обновите список и повторите действие.";
                    break;
                case DesktopTaskWriteResult<DesktopTaskDto>.ValidationFailure validation:
                    ScreenMessage = validation.Message;
                    ClearTransition();
                    break;
                default:
                    ScreenMessage = "Не удалось изменить статус задачи.";
                    ClearTransition();
                    break;
            }
            if (ScreenMessage is not null) Announcement = ScreenMessage;
        }
        catch (OperationCanceledException) when (_mutationCancellation.IsCancellationRequested)
        {
        }
        finally
        {
            IsMutationBusy = false;
            _mutationGate.Release();
        }
    }

    private bool CanChangeSelectedTaskStatus => IsActive && CanChangeStatus && !IsBusy
        && !IsMutationBusy && Editor is null && Workspace?.IsBusy != true && Workspace?.IsChangingDocuments != true
        && string.IsNullOrEmpty(Workspace?.CheckText) && string.IsNullOrEmpty(Workspace?.Comment)
        && SelectedItem is not null;

    private bool HasCurrentReviewDetails => DetailsState == TaskDetailsState.Loaded
        && SelectedDetails?.Id == SelectedItem?.Id && SelectedDetails?.Source.Status == DesktopTaskStatus.Review;

    private bool CanConfirmTransition => CanChangeSelectedTaskStatus && PendingTransition is { } target
        && _transitionRetryAvailable && TransitionReason.Length <= 2000
        && (SelectedItem!.Source.Status != DesktopTaskStatus.Review || target != DesktopTaskStatus.InProgress || HasCurrentReviewDetails)
        && IsAllowedTransition(SelectedItem.Source.Status, target);

    private bool CanBeginTransition(object? parameter) =>
        TryReadStatus(parameter, out var status) && CanTransitionTo(status);

    private bool CanTransitionTo(DesktopTaskStatus target)
    {
        if (!CanChangeSelectedTaskStatus || PendingTransition.HasValue)
        {
            return false;
        }

        var current = SelectedItem!.Source.Status;
        if (current == DesktopTaskStatus.Review && target == DesktopTaskStatus.InProgress && !HasCurrentReviewDetails) return false;
        if (current is DesktopTaskStatus.Completed or DesktopTaskStatus.Cancelled) return false;
        return IsAllowedTransition(current, target);
    }

    internal static bool IsAllowedTransition(DesktopTaskStatus current, DesktopTaskStatus target) =>
        Enum.TryParse<Task.Domain.TaskWorkStatus>(current.ToString(), out var from)
        && Enum.TryParse<Task.Domain.TaskWorkStatus>(target.ToString(), out var to)
        && Task.Domain.TaskRules.CanTransition(from, to);

    private static bool TryReadStatus(object? parameter, out DesktopTaskStatus status)
    {
        if (parameter is DesktopTaskStatus typed)
        {
            status = typed;
            return true;
        }

        return Enum.TryParse(parameter?.ToString(), ignoreCase: true, out status);
    }

    private void ClearTransition()
    {
        _pendingTransitionCommand = null;
        PendingTransition = null;
        TransitionReason = string.Empty;
        _transitionRetryAvailable = true;
    }

    private async global::System.Threading.Tasks.Task EnableTransitionRetryAsync(long generation, Guid taskId)
    {
        await global::System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(true);
        if (generation == Volatile.Read(ref _mutationGeneration) && SelectedItem?.Id == taskId
            && PendingTransition.HasValue)
        {
            _transitionRetryAvailable = true;
            ScreenMessage = "Смену статуса можно безопасно повторить с тем же ключом.";
            ConfirmTransitionCommand.RaiseCanExecuteChanged();
        }
    }

    private Guid? _refreshingDocumentTask;

    private void ApplyServerTask(DesktopTaskDto task)
    {
        CancelDetailsLoad();
        _allTasks = _allTasks.Any(existing => existing.Id == task.Id)
            ? _allTasks.Select(existing => existing.Id == task.Id ? task : existing).ToArray()
            : _allTasks.Prepend(task).ToArray();
        UpdateProjectFilters();
        var keepDocuments = Workspace?.IsChangingDocuments == true && SelectedDetails?.Id == task.Id;
        if (keepDocuments) _refreshingDocumentTask = task.Id;
        try { ApplyFilters(task.Id); }
        finally { _refreshingDocumentTask = null; }
        if (SelectedItem?.Id == task.Id)
        {
            var details = new TaskDetailsViewModel(task, _displayLookup);
            if (keepDocuments) SetProperty(ref _selectedDetails, details, nameof(SelectedDetails));
            else SelectedDetails = details;
            DetailsState = TaskDetailsState.Loaded;
            DetailMessage = string.Empty;
        }
        SetLoadedState();
        NotifyMutationState();
    }

    private bool IsCurrentMutation(long generation, TaskEditorViewModel editor) =>
        generation == Volatile.Read(ref _mutationGeneration) && ReferenceEquals(Editor, editor) && IsActive;

    public bool CanAttemptSaveEditor => Editor is { CanAttemptSubmit: true } editor
        && !IsMutationBusy && HasCapabilityForEditor(editor);

    private bool CanSaveEditor => Editor?.CanSubmit == true && CanAttemptSaveEditor;

    private bool HasCapabilityForEditor(TaskEditorViewModel editor) => editor.Mode switch
    {
        TaskEditorMode.Create => CanCreate,
        TaskEditorMode.Edit => CanUpdate,
        _ => false,
    };

    private bool CanWrite(string capability) => IsActive
        && _sessionAllowsWrites
        && _networkAvailable
        && !_writePermissionChanged
        && _capabilities.Contains(capability)
        && State is not TasksScreenState.SessionEnded and not TasksScreenState.Forbidden;

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e) => NotifyMutationState();

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TaskEditorViewModel.CanSubmit)
            or nameof(TaskEditorViewModel.HasConflict)
            or nameof(TaskEditorViewModel.IsDiscardConfirmationVisible))
        {
            NotifyMutationState();
        }
    }

    private void NotifyMutationState()
    {
        OnPropertyChanged(nameof(CanAttemptSaveEditor));
        OnPropertyChanged(nameof(CanSelectTaskRows));
        OnPropertyChanged(nameof(CanOpenCreateEditor));
        OnPropertyChanged(nameof(CanAddSubtask));
        OnPropertyChanged(nameof(SubtaskActionHint));
        OpenRowCommand?.RaiseCanExecuteChanged();
        AddSubtaskCommand?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanCreateSimilar));
        OnPropertyChanged(nameof(CanCreateFromShell));
        OnPropertyChanged(nameof(CanUpdate));
        OnPropertyChanged(nameof(CanChangeStatus));
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(WriteAccessText));
        OnPropertyChanged(nameof(CreateActionHint));
        OnPropertyChanged(nameof(ShowSavedTaskAction));
        OnPropertyChanged(nameof(SavedTaskHiddenByFilters));
        OpenSavedTaskCommand?.RaiseCanExecuteChanged();
        CreateAnotherTaskCommand?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanTrash));
        OnPropertyChanged(nameof(CanTrashRows));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanReturnForRework));
        OnPropertyChanged(nameof(TransitionConfirmationLabel));
        OnPropertyChanged(nameof(CanSubmitForReview));
        OnPropertyChanged(nameof(CanComplete));
        OnPropertyChanged(nameof(CanCancel));
        NewTaskCommand?.RaiseCanExecuteChanged();
        CreateSimilarTaskCommand?.RaiseCanExecuteChanged();
        EditTaskCommand?.RaiseCanExecuteChanged();
        LoadOptionsCommand?.RaiseCanExecuteChanged();
        SaveEditorCommand?.RaiseCanExecuteChanged();
        CancelEditorCommand?.RaiseCanExecuteChanged();
        DiscardEditorCommand?.RaiseCanExecuteChanged();
        ContinueEditingCommand?.RaiseCanExecuteChanged();
        ReloadConflictCommand?.RaiseCanExecuteChanged();
        TransitionCommand?.RaiseCanExecuteChanged();
        ConfirmTransitionCommand?.RaiseCanExecuteChanged();
        CancelTransitionCommand?.RaiseCanExecuteChanged();
    }

    private async global::System.Threading.Tasks.Task<TaskDisplayLookup> LoadDisplayLookupAsync(CancellationToken cancellationToken)
    {
        if (_client is not IDesktopTaskWorkspaceClient workspace) return TaskDisplayLookup.Empty;
        try
        {
            var result = await workspace.GetOptionsAsync(string.Empty, cancellationToken).ConfigureAwait(true);
            return result.Succeeded && result.Body is not null
                ? TaskDisplayLookup.From(result.Body)
                : TaskDisplayLookup.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return TaskDisplayLookup.Empty;
        }
    }

    private void UpdateProjectFilters()
    {
        var selected = SelectedProjectFilter;
        var projects = _allTasks.Select(task => task.Card?.ProjectId).Distinct()
            .Select(id => new TaskProjectFilter(id, id.HasValue
                ? _displayLookup.Projects.GetValueOrDefault(id.Value) ?? "Проект назначен"
                : "Без проекта"))
            .OrderBy(option => option.Name, StringComparer.CurrentCulture).ThenBy(option => option.ProjectId)
            .ToArray();
        // Use neutral ordinal suffixes for equal names; never expose inaccessible names or IDs.
        projects = projects.GroupBy(option => option.Name).SelectMany(group => group.Count() == 1
            ? group : group.Select((option, index) => option with { Name = $"{option.Name} ({index + 1})" })).ToArray();
        var options = new[] { TaskProjectFilter.AllProjects }.Concat(projects).ToArray();
        _selectedProjectFilter = options.FirstOrDefault(option => option.IsAll == selected.IsAll
            && option.ProjectId == selected.ProjectId) ?? TaskProjectFilter.AllProjects;
        ProjectFilters = options;
        OnPropertyChanged(nameof(SelectedProjectFilter));
        NotifyFilterState();
    }

    private void ApplyFilters(Guid? selectedId, bool localOnly = false)
    {
        var existingRows = Items.ToDictionary(item => item.Id);
        var now = _filterTimeProvider.GetUtcNow();
        var filtered = _allTasks.Where(task =>
            (!SelectedStatusFilter.HasValue || task.Status == SelectedStatusFilter.Value)
            && (SelectedProjectFilter.IsAll || task.Card?.ProjectId == SelectedProjectFilter.ProjectId)
            && (!SelectedPriorityFilter.HasValue || task.Priority == SelectedPriorityFilter.Value)
            && TaskDeadlineFiltering.Matches(task, SelectedDeadlineFilter, now, _filterTimeProvider.LocalTimeZone));
        var projected = TaskSorting.Apply(filtered, SelectedSortOrder, _filterTimeProvider.LocalTimeZone).Select(task =>
        {
            var feedback = GetCompletionFeedback(task);
            return existingRows.TryGetValue(task.Id, out var row) && ReferenceEquals(row.Source, task)
                && ReferenceEquals(row.DisplayLookup, _displayLookup)
                && ReferenceEquals(row.CompletionFeedback, feedback)
                    ? row : new TaskItemViewModel(task, _displayLookup, feedback);
        });
        var replacement = projected.ToArray();
        _replacingFilteredItems = true;
        try { Items = replacement; }
        finally { _replacingFilteredItems = false; }
        SelectedItem = selectedId.HasValue
            ? replacement.FirstOrDefault(item => item.Id == selectedId.Value) ?? (localOnly ? null : replacement.FirstOrDefault())
            : localOnly ? null : replacement.FirstOrDefault();
    }

    private static DesktopTaskDto[] DeduplicateTasks(IEnumerable<DesktopTaskDto> tasks) => tasks
        .GroupBy(task => task.Id)
        // A later cursor page must not overwrite a confirmed newer version. On equal versions
        // prefer the most recent response, as before. Refresh still replaces the authorized set.
        .Select(group => group.Reverse().MaxBy(task => task.Version)!).ToArray();

    private void NotifyFilterState()
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        ResetFiltersCommand.RaiseCanExecuteChanged();
    }

    private void SetLoadedState()
    {
        State = _allTasks.Count > 0 ? TasksScreenState.Loaded : TasksScreenState.Empty;
        ScreenMessage = _allTasks.Count > 0 ? null : "Активных задач нет.";
    }

    private void ApplyCancellationState()
    {
        if (!IsActive)
        {
            return;
        }

        State = TasksScreenState.Cancelled;
        ScreenMessage = "Загрузка отменена. Нажмите «Обновить», чтобы повторить.";
    }

    private void ClearTaskData()
    {
        ResetCompletionFeedback();
        _allTasks = Array.Empty<DesktopTaskDto>();
        Items = Array.Empty<TaskItemViewModel>();
        ProjectFilters = [TaskProjectFilter.AllProjects];
        _selectedProjectFilter = TaskProjectFilter.AllProjects;
        OnPropertyChanged(nameof(SelectedProjectFilter));
        SetNextCursor(null);
        SelectedItem = null;
        SelectedDetails = null;
        NotifyFilterState();
    }

    private void SetNextCursor(string? value)
    {
        _nextCursor = string.IsNullOrWhiteSpace(value) ? null : value;
        OnPropertyChanged(nameof(HasNextPage));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        OnPropertyChanged(nameof(DisplayedCountText));
        OnPropertyChanged(nameof(LoadedTaskCountText));
        RaiseCommandStateChanged();
    }

    private CancellationTokenSource CreateActivationLink(CancellationToken cancellationToken) =>
        CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _activationCancellation?.Token ?? CancellationToken.None);

    private void CancelDetailsLoad()
    {
        Interlocked.Increment(ref _detailGeneration);
        _detailCancellation?.Cancel();
        _detailCancellation?.Dispose();
        _detailCancellation = null;
    }

    private void RaiseCommandStateChanged()
    {
        RefreshCommand?.RaiseCanExecuteChanged();
        LoadMoreCommand?.RaiseCanExecuteChanged();
    }

    private void RecordSuccessfulRefresh()
    {
        _lastSuccessfulRefreshAt = DateTimeOffset.Now;
        OnPropertyChanged(nameof(HasSuccessfulRefresh));
        OnPropertyChanged(nameof(LastSuccessfulRefreshText));
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
