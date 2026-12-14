using Task.Desktop.Personal;
using Task.Desktop.Analytics;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Modes;

public sealed record PersonalSection(string Title, string Description);

/// <summary>Local application model. No sessions, endpoints or corporate clients.</summary>
public sealed class PersonalApplicationModel : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly PersonalTaskStore? _store;
    private readonly TimeProvider _clock = TimeProvider.System;
    public PersonalApplicationModel() { }
    public PersonalApplicationModel(string dataRoot, TimeProvider? clock = null)
        : this(dataRoot, clock, null) { }
    internal PersonalApplicationModel(string dataRoot, TimeProvider? clock, PersonalStoreOwnership? ownership, bool restoring = false, Action<UsageEvent>? usage = null)
    {
        var time = _clock = clock ?? TimeProvider.System;
        _store = new(new PersonalDataPaths(dataRoot), time, ownership, restoring: restoring) { Usage = usage };
        try
        {
            var calendarClient = new PersonalCalendarClient(_store);
            var tasksClient = new PersonalTasksClient(_store);
            Tasks = new(tasksClient, Sections, _store.Projects, calendarClient, time);
            Planning = new(_store, time);
            Workspace = new(_store);
            Inventory = new PersonalInventoryClient(_store, time);
            var recurrence = new RecurrencePaneViewModel(new PersonalRecurrenceClient(_store), _store.LocalActorId, true, tasksClient);
            Tasks.InlineSeries = recurrence;
            Calendar = new(calendarClient, ["Calendar.Read", "CalendarEvent.Create", "CalendarEvent.Update", "CalendarEvent.Delete", "Recurrence.Read", "Recurrence.Manage"],
                recurrence: recurrence, clock: time.GetUtcNow, personal: true,
                firstDay: () => (DayOfWeek)(_store.WorkspaceSettings().FirstDayOfWeek % 7),
                workdayStart: () => TimeOnly.Parse(_store.WorkspaceSettings().WorkdayStart),
                userSettings: _ => System.Threading.Tasks.Task.FromResult<Task.Desktop.Work.DesktopWorkResult<Task.Desktop.Work.DesktopUserSettings>>(
                    new Task.Desktop.Work.DesktopWorkResult<Task.Desktop.Work.DesktopUserSettings>.Succeeded(_store.WorkspaceSettings())),
                projects: () => new CalendarProjectChoice[] { new(null, "Без проекта") }.Concat(_store.Projects().Where(p => p.Lifecycle == "active").Select(p => new CalendarProjectChoice(p.Id, p.Name))).ToArray())
            { Usage = usage, AgendaTasks = tasksClient };
            _ = _store.List();
            _ = _store.Projects();
        }
        catch { Dispose(); throw; }
    }
    internal WorkdayViewModel? CreateWorkday(Infrastructure.ViewStateStore preferences)
    {
        if (_store is null) return null;
        return new(preferences, _clock,
            _ => System.Threading.Tasks.Task.FromResult<Work.DesktopUserSettings?>(_store.WorkspaceSettings()),
            (day, end, ct) => System.Threading.Tasks.Task.Run(() => _store.ReadDay(day, end, _clock.LocalTimeZone), ct),
            (from, end, ct) => System.Threading.Tasks.Task.Run<Task.Application.WorkweekResults?>(() => _store.ReadWeek(from, end), ct),
            () => !IsDisposed, () => !IsDisposed,
            _ => System.Threading.Tasks.Task.FromResult(Notifications.NotificationPresentationPolicy.Allows(
                _store.WorkspaceNotificationPreferences(), _clock.GetUtcNow())));
    }

    internal PersonalTaskStore Store => _store ?? throw new InvalidOperationException("Personal storage not initialized.");
    public PersonalTasksViewModel? Tasks { get; }
    public PersonalPlanningViewModel? Planning { get; }
    public CalendarViewModel? Calendar { get; }
    public PersonalWorkspaceViewModel? Workspace { get; }
    public Inventory.IDesktopInventoryClient? Inventory { get; }
    public bool IsBusy => Tasks?.IsBusy == true || Planning?.IsBusy == true || Calendar?.IsBusy == true || Calendar?.Recurrence?.IsBusy == true || Workspace?.IsBusy == true;
    internal IReadOnlyList<ModeSwitchEditor> InspectDrafts()
    {
        var editors = new List<ModeSwitchEditor>();
        if (Tasks is { } tasks) editors.AddRange(tasks.InspectDrafts());
        if (Planning is { } planning) editors.AddRange(planning.InspectDrafts());
        if (Workspace is { } workspace) editors.AddRange(workspace.InspectDrafts());
        if (Calendar is { } calendar)
        {
            editors.Add(new("Личное событие", () => calendar.Editor is not null, () => calendar.IsSaving, calendar.SaveEventCommand));
            if (calendar.Recurrence is { } recurrence)
            {
                var revision = recurrence.SuccessfulSaveRevision;
                editors.Add(new("Личные повторения", () => recurrence.IsOpen && recurrence.SuccessfulSaveRevision == revision,
                    () => recurrence.IsBusy, recurrence.SaveCommand, () => recurrence.SuccessfulSaveRevision > revision));
            }
        }
        return editors;
    }
    internal IReadOnlyList<PersonalNotification> ClaimPresentations() => _store?.ClaimPresentations() ?? [];
    internal void CompletePresentation(Guid id, bool accepted) => _store?.CompletePresentation(id, accepted);
    internal bool NotificationSound => _store?.WorkspaceNotificationPreferences().SoundEnabled != false;
    public ApplicationMode Mode => ApplicationMode.Personal;
    public bool IsDisposed { get; private set; }
    public CancellationToken Lifetime => _lifetime.Token;
    public IReadOnlyList<PersonalSection> Sections { get; } =
    [
        new("Сегодня", "Личные задачи, запланированные на сегодня, и задачи с наступившим сроком."),
        new("Задачи", "Все личные задачи, включая выполненные."),
        new("Пометки", "Быстрый сбор задач. Откройте задачу, чтобы добавить описание или планирование."),
        new("Настройки", "Выбран режим Personal. Используйте «Сменить режим» для перехода в пространство компании."),
    ];
    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        _lifetime.Cancel();
        Tasks?.Dispose();
        Calendar?.Dispose();
        Planning?.Dispose();
        Workspace?.Dispose();
        _store?.Dispose();
        _lifetime.Dispose();
    }
}

internal sealed class PersonalApplicationContext(
    global::System.Windows.Application application, string dataRoot, Action shutdown, Action switchMode, Action corporate, ProductAnalytics? analytics = null) : IApplicationExecutionContext
{
    private global::System.Windows.Window? _window;
    private PersonalApplicationModel? _model;
    private PersonalStoreOwnership? _ownership;
    private readonly PersonalDataPaths _paths = new(dataRoot);
    private bool _disposed;
    private readonly PersonalPassword _password = new(new PersonalDataPaths(dataRoot), TimeProvider.System);
    private PersonalBackupService BackupService => new(_paths, _ownership ?? throw new PersonalStoreBusyException());
    public ApplicationMode Mode => ApplicationMode.Personal;
    public event Action? ReadyToPersistMode;
    public event Action? StartupCancelled;
    public void SetModeTransitionPending(bool value)
    {
        if (_window is not null) _window.IsEnabled = !value;
    }
    public global::System.Threading.Tasks.Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            _ownership = PersonalStoreOwnership.Acquire(_paths);
        }
        catch (Exception error)
        {
            ShowRecovery(error);
            return global::System.Threading.Tasks.Task.CompletedTask;
        }

        // Do not expose recovery or backup actions before authentication.
        try
        {
            if (_password.Enabled)
            {
                var form = new PersonalPasswordForm(_password, PasswordAction.Unlock);
                var login = form.InWindow();
                form.Completed += OpenWorkspace;
                form.Cancel.Content = "В рабочий режим";
                form.Cancel.Click += (_, _) => corporate();
                Show(login);
            }
            else OpenWorkspace();
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            global::System.Windows.MessageBox.Show("Не удалось прочитать настройки пароля. Проверьте папку личных данных.",
                "Личное пространство");
            if (StartupCancelled is { } cancel) cancel();
            else shutdown();
        }
        return global::System.Threading.Tasks.Task.CompletedTask;
    }

    private void OpenWorkspace()
    {
        try { Open(); ShowPersonal(); }
        catch (Exception error) { ShowRecovery(error); }
    }
    private void Open(bool restoring = false) => _model = new(dataRoot, null, _ownership, restoring, usage => analytics?.Record(usage, Mode));
    private void CloseModel() { _model?.Dispose(); _model = null; }
    private void ShowPersonal()
    {
        var viewState = new Infrastructure.ViewStateStore(dataRoot, "personal",
            _model!.Store.LocalActorId, Infrastructure.ViewState.DeviceNamespace);
        var window = new PersonalWindow(_model, enableWindowsIntegrations: true, viewState: viewState);
        window.ConfigurePassword(_password);
        Infrastructure.ViewState.Attach(window, viewState);
        window.SwitchModeRequested += switchMode;
        window.BackupRequested += Backup;
        window.RestoreRequested += Restore;
        Show(window);
        ReadyToPersistMode?.Invoke();
        analytics?.ModeOpened(Mode);
    }
    private void ShowRecovery(Exception error)
    {
        CloseModel();
        var window = new PersonalRecoveryWindow(error.Message, _paths.DatabasePath, _ownership is not null,
            _ownership is not null && BackupService.HasPendingRestore);
        window.RestoreRequested += Restore;
        window.CorporateRequested += corporate;
        window.ExitRequested += shutdown;
        window.SafetyRequested += () =>
        {
            try { BackupService.RecoverSafetyCopy(); Open(); ShowPersonal(); }
            catch (Exception failure) { ShowRecovery(failure); }
        };
        Show(window);
    }
    private void Show(global::System.Windows.Window next)
    {
        var old = _window;
        _window = next;
        next.Closed += OnClosed;
        application.MainWindow = next;
        next.Show();
        if (old is not null) { old.Closed -= OnClosed; if (old is PersonalWindow personal) personal.CloseForContextTransition(); else old.Close(); old.DataContext = null; }
    }
    public void Reactivate()
    {
        if (_window is null) return;
        application.MainWindow = _window;
        _window.IsEnabled = true;
        if (!_window.IsVisible) _window.Show();
        _window.Activate();
    }
    private void Backup()
    {
        if (_model is null || _model.IsBusy) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Резервная копия «Варава Дент»|*.taskbackup", DefaultExt = ".taskbackup", FileName = $"Task-Personal-{DateTime.Now:yyyyMMdd-HHmmss}.taskbackup" };
        if (dialog.ShowDialog(_window) != true) return;
        try
        {
            BackupService.Backup(_model.Store, dialog.FileName);
            PersonalConfirmationDialog.Notice(_window!, "Резервная копия создана", "Копия записана и проверена. Файлы каталога в неё не входят.");
        }
        catch (Exception error) { ReportFailure("Резервная копия не создана. Исходная база не изменена.", error); }
    }
    private void Restore()
    {
        if (_ownership is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Резервная копия «Варава Дент»|*.taskbackup" };
        if (dialog.ShowDialog(_window) != true) return;
        if (_model is { } model && (model.IsBusy || model.InspectDrafts().Any(d => d.HasState())))
        {
            PersonalConfirmationDialog.Notice(_window!, "Восстановление из копии", "Перед восстановлением сохраните или отмените открытые редакторы.");
            return;
        }
        if (!PersonalConfirmationDialog.Confirm(_window!, "Восстановить личное пространство?", "Данные будут заменены выбранной копией. Перед заменой приложение сохранит страховочную копию текущей базы.", "Восстановить")) return;
        try
        {
            var safety = BackupService.Restore(dialog.FileName, CloseModel, () => Open(restoring: true));
            ShowPersonal();
            PersonalConfirmationDialog.Notice(_window!, "Личное пространство восстановлено", "Данные из резервной копии готовы к работе. Страховочная копия прежней базы сохранена.", $"Страховочная копия: {safety}");
        }
        catch (Exception error)
        {
            if (_model is null) ShowRecovery(error);
            else ShowPersonal();
            ReportFailure("Восстановление не выполнено. Исходная база или её страховочная копия сохранены.", error);
        }
    }
    private void ReportFailure(string message, Exception error) => PersonalConfirmationDialog.Notice(_window!, "Не удалось выполнить действие", message, error.Message);
    public async global::System.Threading.Tasks.Task<bool> PrepareSwitchAsync()
    {
        if (_model is null) return true;
        var editors = _window is PersonalWindow window ? window.InspectEditors() : _model.InspectDrafts();
        return await ModeSwitchGuard.PrepareAsync(editors, () => !_model.IsBusy,
            (names, canSave) => ModeSwitchDialog.Choose(_window!, names, canSave));
    }
    private void OnClosed(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (StartupCancelled is { } cancel) cancel();
        else shutdown();
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseModel();
        _ownership?.Dispose(); _ownership = null;
        if (_window is not null) { _window.Closed -= OnClosed; if (_window is PersonalWindow personal) personal.CloseForContextTransition(); else _window.Close(); _window.DataContext = null; _window = null; }
    }
}
