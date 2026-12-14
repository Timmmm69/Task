using System.ComponentModel;
using Task.Desktop.Modes;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Personal;

/// <summary>Presentation routing only; local models keep their storage and drafts.</summary>
public sealed partial class PersonalShellViewModel : ViewModelBase, IDisposable
{
    private readonly PersonalApplicationModel _model;
    private NavigationSection _selectedSection;
    private bool _backgroundAvailable;
    private Guid? _requestedTaskId;
    public bool BackgroundAvailable { get => _backgroundAvailable; internal set => SetProperty(ref _backgroundAvailable, value); }
    public PersonalShellViewModel(PersonalApplicationModel model, Infrastructure.ViewStateStore? viewState = null)
    {
        _model = model;
        if (viewState is not null) Workday = model.CreateWorkday(viewState);
        if (Workday is not null && model.Workspace is not null) model.Workspace.Hub.UserSettingsApplied += Workday.UpdateSettings;
        if (viewState is not null && Tasks is not null) Tasks.AttachViewState(viewState);
        AddProjectTaskCommand = new(async (_, _) => await OpenProjectTaskAsync(), _ => CanAddProjectTask);
        if (viewState is not null) WorkPreferences = new(viewState, Sections, section => section.Route switch
        {
            "today" or "inbox" or "tasks" or "monthly-plan" => Tasks is not null,
            "calendar" => CanPlanToday,
            "projects" => CanOpenProjects,
            _ => false,
        });
        PlanTodayCommand = new(async (_, token) =>
        {
            if (Calendar is not { } calendar) return;
            SelectedSection = Sections.First(section => section.Route == "calendar");
            await calendar.GoTodayAsync(token);
        }, _ => CanNavigate && CanPlanToday);
        OpenProjectsCommand = new((_, _) =>
        {
            SelectedSection = Sections.First(section => section.Route == "projects");
            return System.Threading.Tasks.Task.CompletedTask;
        }, _ => CanNavigate && CanOpenProjects);
        _selectedSection = Sections[0];
        Palette = new(model.Workspace?.Hub, PaletteCommands, this);
        foreach (var child in Children) child.PropertyChanged += OnChildChanged;
        if (Tasks is { } tasks) tasks.OpenTasksRequested += OpenTasks;
        if (Calendar is { } calendar)
        {
            calendar.CanRecordThought = () => CanNavigate && Tasks is not null && Tasks.NewCommand.CanExecute(null);
            calendar.RecordThoughtAtDate = OpenCalendarThoughtAsync;
        }
        if (model.Workspace is { } workspace) workspace.OpenObjectRequested += OpenObject;
        if (model.Planning is { } planning) planning.OpenObjectRequested += OpenObject;
        ApplyRoute();
    }
    public WorkdayViewModel? Workday { get; }
    public WorkPreferencesViewModel? WorkPreferences { get; }
    public AsyncCommand? NewTaskCommand => Tasks?.NewCommand;
    public AsyncCommand PlanTodayCommand { get; }
    public AsyncCommand OpenProjectsCommand { get; }
    public bool CanCreateFromToday => Tasks is not null;
    public bool CanPlanToday => Calendar?.CanRead == true;
    public bool CanOpenProjects => Planning is not null;

    internal void RestoreWorkPreferences()
    {
        if (WorkPreferences is null) return;
        WorkPreferences.Restore(Calendar);
        if (SelectedSection == Sections[0] && WorkPreferences.StartupSection is { } section) SelectedSection = section;
    }

    public PersonalTasksViewModel? Tasks => _model.Tasks;
    public MonthlyTasksViewModel? MonthlyPlan => Tasks?.MonthlyPlan;
    public PersonalPlanningViewModel? Planning => _model.Planning;
    public CalendarViewModel? Calendar => _model.Calendar;
    public PersonalWorkspaceViewModel? Workspace => _model.Workspace;
    public Inventory.IDesktopInventoryClient? Inventory => _model.Inventory;
    public IReadOnlyList<NavigationSection> Sections { get; } =
    [
        new("today", "Сегодня", "", "Task.Icon.Today", "Посмотрите план на сегодня"),
        new("inbox", "Пометки", "", "Task.Icon.Inbox", "Запишите сейчас, разберите позже"),
        new("calendar", "Календарь", "", "Task.Icon.Calendar", "Личное расписание"),
        new("tasks", "Задачи", "", "Task.Icon.Tasks", "Найдите задачу и измените её детали"),
        new("monthly-plan", "План на месяц", "", "Task.Icon.Calendar", "Задачи за выбранный месяц"),
        new("projects", "Проекты", "", "Task.Icon.Projects", "Личные проекты"),
        new("inventory", "Материалы", "", "Task.Icon.Inventory", "Личный склад"),
        new("catalog", "Каталог", "", "Task.Icon.Catalog", "Файлы и папки"),
        new("contacts", "Контрагенты", "", "Task.Icon.Contacts", "Личные контрагенты"),
        new("search", "Поиск", "", "Task.Icon.Search", "Поиск по личному пространству"),
        new("notifications", "Уведомления", "", "Task.Icon.Notifications", "Напоминания и события"),
        new("archive", "Архив", "", "Task.Icon.Archive", "Архивные записи"),
        new("trash", "Корзина", "", "Task.Icon.Trash", "Удалённые записи"),
        new("settings", "Настройки", "", "Task.Icon.Settings", "Параметры приложения"),
    ];
    public NavigationSection SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (!CanNavigate || !Sections.Contains(value) || ReferenceEquals(_selectedSection, value)) return;
            if (IsCalendar) Calendar?.ClearCreationDay();
            _selectedSection = value;
            ApplyRoute();
            foreach (var name in new[] { nameof(IsTasks), nameof(IsMonthlyPlan), nameof(IsProjects), nameof(IsCalendar), nameof(IsNotifications), nameof(IsWorkspace), nameof(IsSettings), nameof(IsInventory) }) OnPropertyChanged(name);
            OnPropertyChanged(nameof(SelectedSection));
        }
    }
    public bool IsTasks => SelectedSection.Route is "today" or "inbox" or "tasks";
    public bool IsMonthlyPlan => SelectedSection.Route == "monthly-plan";
    public bool IsInventory => SelectedSection.Route == "inventory";
    public bool IsProjects => SelectedSection.Route == "projects";
    public bool IsCalendar => SelectedSection.Route == "calendar";
    public bool IsNotifications => SelectedSection.Route == "notifications";
    public bool IsSettings => SelectedSection.Route == "settings";
    public bool IsWorkspace => SelectedSection.Route is "catalog" or "contacts" or "search" or "archive" or "trash" or "settings";
    public bool CanNavigate => !_model.IsBusy && Tasks?.HasDrafts != true && Planning?.IsProjectEditing != true && Calendar?.Editor is null && Calendar?.Recurrence?.IsOpen != true;
    public string NavigationHint => CanNavigate ? "Данные сохраняются на этом компьютере" : "Завершите редактирование, чтобы перейти в другой раздел";
    private IEnumerable<ViewModelBase> Children => new ViewModelBase?[] { Tasks, Planning, Calendar, Calendar?.Recurrence, Workspace, Workspace?.Hub }.OfType<ViewModelBase>();
    private void OnChildChanged(object? sender, PropertyChangedEventArgs e)
    {
        Calendar?.RecordThoughtCommand.RaiseCanExecuteChanged();
        PlanTodayCommand.RaiseCanExecuteChanged();
        OpenProjectsCommand.RaiseCanExecuteChanged();
        AddProjectTaskCommand.RaiseCanExecuteChanged(); OnPropertyChanged(nameof(ProjectTaskActionHint));
        if (ReferenceEquals(sender, Tasks) && e.PropertyName == nameof(PersonalTasksViewModel.Items)) SelectRequestedTask();
        OnPropertyChanged(nameof(CanNavigate)); OnPropertyChanged(nameof(NavigationHint));
    }
    private void ApplyRoute()
    {
        if (IsTasks && Tasks is { } tasks) tasks.SelectedSection = _model.Sections.First(s => s.Title == SelectedSection.Title);
        if (IsMonthlyPlan && MonthlyPlan is { } plan) _ = plan.ActivateAsync(); else MonthlyPlan?.Deactivate();
        if (IsWorkspace && Workspace is { } workspace)
        {
            var area = workspace.Areas.First(a => a.Title == SelectedSection.Title);
            if (workspace.Area == area) workspace.Hub.Activate(area.Area);
            else workspace.Area = area;
        }
    }
    private void OpenObject(string type, Guid id)
    {
        if (!CanNavigate) return;
        var route = type switch { "task" => "tasks", "project" => "projects", "calendar_event" => "calendar", "contact" => "contacts", "catalog_item" => "catalog", _ => null };
        if (route is null) return;
        if (type == "task") _requestedTaskId = id;
        SelectedSection = Sections.First(s => s.Route == route);
        SelectRequestedTask();
        if (type == "catalog_item") Workspace?.RevealProjectFile(id);
        if (type == "project" && Planning is { } planning) planning.SelectedProject = planning.Projects.FirstOrDefault(p => p.Id == id);
        if (type == "calendar_event" && Calendar is { } calendar) _ = calendar.OpenEventByIdAsync(id);
    }
    private async global::System.Threading.Tasks.Task OpenCalendarThoughtAsync(DateOnly date, CancellationToken token)
    {
        if (!CanNavigate || Tasks is null || token.IsCancellationRequested) return;
        SelectedSection = Sections.First(section => section.Route == "inbox");
        await Tasks.OpenCalendarThoughtAsync(date);
        if (Tasks.HasCaptureScheduledDate) InboxCaptureRequested?.Invoke();
    }
    internal void OpenTasks(Guid? id)
    {
        if (!CanNavigate) return;
        var isSavedTask = id is { } savedId && Tasks?.IsLastSavedTask(savedId) == true;
        _requestedTaskId = null;
        SelectedSection = Sections.First(s => s.Route == "tasks");
        if (id is { } taskId && (!isSavedTask || Tasks?.SelectSavedTask(taskId) != true))
        {
            _requestedTaskId = id;
            SelectRequestedTask();
        }
    }
    private void SelectRequestedTask()
    {
        if (SelectedSection.Route != "tasks" || _requestedTaskId is not { } id || Tasks is not { } tasks) return;
        if (tasks.Items.FirstOrDefault(t => t.Source.Id == id) is not { } item) return;
        _requestedTaskId = null;
        tasks.Selected = item;
    }
    public void Dispose()
    {
        MonthlyPlan?.Deactivate();
        if (Workday is not null && _model.Workspace is not null) _model.Workspace.Hub.UserSettingsApplied -= Workday.UpdateSettings;
        Workday?.Dispose();
        WorkPreferences?.Dispose();
        PlanTodayCommand.Dispose();
        OpenProjectsCommand.Dispose();
        AddProjectTaskCommand.Dispose();
        Palette.Dispose();
        foreach (var child in Children) child.PropertyChanged -= OnChildChanged;
        if (Tasks is { } tasks) tasks.OpenTasksRequested -= OpenTasks;
        if (Workspace is { } workspace) workspace.OpenObjectRequested -= OpenObject;
        if (Planning is { } planning) planning.OpenObjectRequested -= OpenObject;
    }
}
