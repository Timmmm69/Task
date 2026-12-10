using System.ComponentModel;
using System.Globalization;
using Task.Desktop.Projects;
using Task.Desktop.TaskApi;
using Task.Desktop.Administration;

namespace Task.Desktop.ViewModels;

public enum ProjectsScreenState { Idle, Loading, Loaded, Empty, Forbidden, SessionEnded, Failed }

public sealed record ProjectStatusOption(DesktopProjectStatus Value, string Text);

public sealed class ProjectItemViewModel : ViewModelBase
{
    public ProjectItemViewModel(DesktopProjectDto source) => Source = source;
    public DesktopProjectDto Source { get; private set; }
    public Guid Id => Source.Id;
    public string Name => Source.Name;
    private string _ownerText = "Учётная запись · имя недоступно";
    private string? _managerText;
    public string OwnerText => _ownerText;
    public string ManagerText => Source.ManagerUserId is null ? "Не назначен" : _managerText ?? "Учётная запись · имя недоступно";
    public void SetPeopleNames(string? owner, string? manager)
    { _ownerText = owner ?? "Учётная запись · имя недоступно"; _managerText = manager; OnPropertyChanged(nameof(OwnerText)); OnPropertyChanged(nameof(ManagerText)); }
    public string Description => string.IsNullOrWhiteSpace(Source.Description) ? "Описание не указано" : Source.Description;
    public string StatusText => LocalizeStatus(Source.Status);
    public string DatesText => Source.StartDate is null && Source.PlannedEndDate is null ? "Сроки не указаны"
        : $"{Source.StartDate?.ToString("dd.MM.yyyy") ?? "—"} — {Source.PlannedEndDate?.ToString("dd.MM.yyyy") ?? "—"}";
    public void Replace(DesktopProjectDto source)
    {
        Source = source;
        OnPropertyChanged(nameof(Source)); OnPropertyChanged(nameof(Name)); OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(DatesText));
        SetPeopleNames(null, null);
    }
    internal void ConfirmVersion(long version)
    {
        if (version <= Source.Version) return;
        Source = Source with { Version = version };
        OnPropertyChanged(nameof(Source));
    }
    public static string LocalizeStatus(DesktopProjectStatus status) => status switch
    { DesktopProjectStatus.Planning => "Планируется", DesktopProjectStatus.Active => "Активный", DesktopProjectStatus.Paused => "Приостановлен", DesktopProjectStatus.Completed => "Завершён", _ => status.ToString() };
}

public sealed class ProjectMemberItemViewModel : ViewModelBase
{
    private DesktopProjectRoleDto? _selectedRole;
    public ProjectMemberItemViewModel(DesktopProjectMemberDto source, IReadOnlyList<DesktopProjectRoleDto> roles)
    { Source = source; Roles = roles; _selectedRole = roles.FirstOrDefault(role => role.Id == source.ProjectRoleId); }
    public DesktopProjectMemberDto Source { get; }
    public Guid UserAccountId => Source.UserAccountId;
    private string _userText = "Учётная запись · имя недоступно";
    public string UserText { get => _userText; private set => SetProperty(ref _userText, value); }
    public void SetName(string? name) => UserText = name ?? "Учётная запись · имя недоступно";
    public IReadOnlyList<DesktopProjectRoleDto> Roles { get; }
    public DesktopProjectRoleDto? SelectedRole { get => _selectedRole; set => SetProperty(ref _selectedRole, value); }
    public string RoleText => SelectedRole?.Name ?? Source.ProjectRoleId.ToString("D");
}

public sealed partial class ProjectEditorViewModel : ViewModelBase, IDisposable
{
    private string _name;
    private string _description;
    private string _managerId;
    private ProjectStatusOption _status;
    private string _startDate;
    private string _plannedEndDate;
    private string? _error;

    public ProjectEditorViewModel(Guid ownerId, DesktopProjectDto? source = null)
    {
        OwnerId = ownerId; Source = source;
        Statuses = new[]
        {
            new ProjectStatusOption(DesktopProjectStatus.Planning, "Планируется"),
            new ProjectStatusOption(DesktopProjectStatus.Active, "Активный"),
            new ProjectStatusOption(DesktopProjectStatus.Paused, "Приостановлен"),
            new ProjectStatusOption(DesktopProjectStatus.Completed, "Завершён")
        };
        _name = source?.Name ?? string.Empty;
        _description = source?.Description ?? string.Empty;
        _managerId = source?.ManagerUserId?.ToString("D") ?? string.Empty;
        _status = Statuses.First(option => option.Value == (source?.Status ?? DesktopProjectStatus.Planning));
        _startDate = source?.StartDate?.ToString("dd.MM.yyyy") ?? string.Empty;
        _plannedEndDate = source?.PlannedEndDate?.ToString("dd.MM.yyyy") ?? string.Empty;
    }

    public DesktopProjectDto? Source { get; private set; }
    public Guid OwnerId { get; }
    public string Heading => Source is null ? "Новый проект" : "Изменить проект";
    public string SubmitText => Source is null ? "Создать" : "Сохранить";
    public IReadOnlyList<ProjectStatusOption> Statuses { get; }
    public string Name { get => _name; set { if (SetProperty(ref _name, value)) Error = null; } }
    public string Description { get => _description; set { if (SetProperty(ref _description, value)) Error = null; } }
    public string ManagerId { get => _managerId; set { if (SetProperty(ref _managerId, value)) Error = null; } }
    public ProjectStatusOption Status { get => _status; set { if (SetProperty(ref _status, value)) Error = null; } }
    public string StartDate { get => _startDate; set { if (SetProperty(ref _startDate, value)) Error = null; } }
    public string PlannedEndDate { get => _plannedEndDate; set { if (SetProperty(ref _plannedEndDate, value)) Error = null; } }
    public string? Error { get => _error; private set => SetProperty(ref _error, value); }

    public bool TryBuild(out DesktopProjectDraft draft)
    {
        draft = null!;
        var name = Name.Trim();
        if (name.Length is < 1 or > 300) return Fail("Укажите название проекта (до 300 символов).");
        if (Description.Length > 10000) return Fail("Описание не должно превышать 10 000 символов.");
        if (!TryGuid(ManagerId, out var manager)) return Fail("Идентификатор руководителя должен быть UUID или пустым.");
        if (UsesManagerPicker && manager is not null && ManagerPicker?.SelectedUserAccountId != manager)
            return Fail("Подтвердите доступного активного руководителя или снимите назначение.");
        if (!TryDate(StartDate, out var start)) return Fail("Дата начала: используйте формат ДД.ММ.ГГГГ.");
        if (!TryDate(PlannedEndDate, out var end)) return Fail("Плановая дата: используйте формат ДД.ММ.ГГГГ.");
        if (start.HasValue && end < start) return Fail("Плановая дата завершения не может быть раньше даты начала.");
        DateTimeOffset? completedAt = Status.Value == DesktopProjectStatus.Completed
            ? Source?.ActualEndAt ?? DateTimeOffset.UtcNow
            : null;
        draft = new(name, string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(), OwnerId, manager,
            Status.Value, start, end, completedAt, Source?.DefaultTimeZone, Source?.ColorCode);
        Error = null; return true;
    }

    public void SetError(string message) => Error = message;
    public void RebaseSource(DesktopProjectDto source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Source?.Id != source.Id) throw new ArgumentException("The server project must match the edited project.", nameof(source));
        Source = source;
        OnPropertyChanged(nameof(Source));
    }
    private bool Fail(string message) { Error = message; return false; }
    private static bool TryGuid(string text, out Guid? value)
    { value = null; if (string.IsNullOrWhiteSpace(text)) return true; if (Guid.TryParse(text.Trim(), out var parsed) && parsed != Guid.Empty) { value = parsed; return true; } return false; }
    private static bool TryDate(string text, out DateOnly? value)
    { value = null; if (string.IsNullOrWhiteSpace(text)) return true; if (DateOnly.TryParseExact(text.Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) { value = parsed; return true; } return false; }
}

public sealed partial class ProjectsViewModel : ViewModelBase, IDisposable, Controls.IQuickDeleteFeedback
{
    private readonly Infrastructure.ClosePendingOperations _closeOperations = new();
    internal bool HasUnconfirmedMutation => _closeOperations.HasPending;

    private readonly IDesktopProjectsApiClient _client;
    private readonly IDesktopTasksApiClient? _tasks;
    private readonly Guid _currentUserId;
    private readonly HashSet<string> _capabilities;
    private CancellationTokenSource? _activation;
    private IReadOnlyList<ProjectItemViewModel> _items = Array.Empty<ProjectItemViewModel>();
    private IReadOnlyList<ProjectMemberItemViewModel> _members = Array.Empty<ProjectMemberItemViewModel>();
    private IReadOnlyList<TaskItemViewModel> _relatedTasks = Array.Empty<TaskItemViewModel>();
    private IReadOnlyList<DesktopProjectRoleDto> _roles = Array.Empty<DesktopProjectRoleDto>();
    private ProjectItemViewModel? _selectedItem;
    private ProjectEditorViewModel? _editor;
    private ProjectsScreenState _state;
    private string? _message;
    private string _newMemberUserId = string.Empty;
    private DesktopProjectRoleDto? _newMemberRole;
    private bool _isDetailLoading;
    private bool _projectConfirmed;
    private CancellationTokenSource? _detailRequest;
    public System.Threading.Tasks.Task CurrentDetailsOperation { get; private set; } = System.Threading.Tasks.Task.CompletedTask;
    private DateTimeOffset? _lastRefresh;
    private string _projectSearchText = string.Empty;
    private string? _projectSearch;
    private string? _projectCursor;
    private readonly HashSet<string> _projectCursors = new(StringComparer.Ordinal);
    private long _projectListGeneration;
    private long _projectNavigationGeneration;
    private bool _sessionAvailable = true;
    private bool _networkAvailable = true;
    private bool _disposed;
    private long _confirmationGeneration;
    internal Func<string, string, string, bool> ConfirmAction { get; set; }

    public ProjectsViewModel(IDesktopProjectsApiClient client, Guid currentUserId,
        IEnumerable<string>? capabilities = null, IDesktopTasksApiClient? tasks = null, IDesktopEmployeeDirectory? directory = null, ProjectFilesViewModel? files = null, ProjectContactsViewModel? contacts = null,
        Func<string, string, string, bool>? confirmAction = null, Work.IDesktopWorkApiClient? trashClient = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        ConfirmAction = confirmAction ?? ((_, _, _) => false);
        if (currentUserId == Guid.Empty) throw new ArgumentException("Current user id must not be empty.", nameof(currentUserId));
        _currentUserId = currentUserId; _tasks = tasks;
        _capabilities = (capabilities ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _directory = directory;
        Files = files; Contacts = contacts;
        InitializeHistory();
        files?.UseLinkState(_projectLinks);
        contacts?.UseLinkState(_projectLinks);
        if (contacts is not null)
        {
            ContactsSection = contacts.Section;
            contacts.VersionConfirmed += LinksVersionConfirmed;
            contacts.SessionExpired += LinksSessionExpired;
        }
        if (files is not null)
        {
            FilesSection = files.Section;
            files.VersionConfirmed += LinksVersionConfirmed;
            files.SessionExpired += LinksSessionExpired;
        }
        LoadRelatedTasksCommand = new(LoadRelatedTasksPageAsync, _ => CanLoadRelatedTasks);
        ReloadMembersCommand = new((_, ct) => SelectedItem is { } item ? LoadMembersSectionAsync(item, ct) : System.Threading.Tasks.Task.CompletedTask,
            _ => IsActive && _sessionAvailable && _networkAvailable && CanReadMembers && _projectConfirmed
                && SelectedItem is not null && !MembersSection.IsLoading && !IsDetailLoading);
        RefreshCommand = new(RefreshAsync, _ => IsActive && _sessionAvailable && CanRead);
        LoadMoreProjectsCommand = new(LoadMoreProjectsAsync, _ => HasMoreProjects && IsActive
            && _sessionAvailable && _networkAvailable && CanRead && State != ProjectsScreenState.Loading);
        NewProjectCommand = new((_, ct) => OpenEditorAsync(null, ct), _ => CanCreate);
        EditProjectCommand = new((_, ct) => OpenEditorAsync(SelectedItem?.Source, ct), _ => CanUpdate && SelectedItem is not null);
        SaveProjectCommand = new(SaveAsync, _ => Editor is not null && (Editor.Source is null ? CanCreate : CanUpdate));
        CancelEditorCommand = new((_, _) => { Editor = null; return System.Threading.Tasks.Task.CompletedTask; });
        DeleteProjectCommand = CorporateTrashCommand.Create<ProjectItemViewModel>(trashClient, _closeOperations, "projects",
            row => (row.Id, row.Source.Version), row => !_disposed && CanWrite("Project.Delete") && Editor is null &&
                Items.Contains(row) && row.Source.LifecycleState == "active", () => !_disposed && _sessionAvailable && _capabilities.Contains("Project.Restore"),
            row => { Items = Items.Where(p => p.Id != row.Id).ToArray(); if (SelectedItem?.Id == row.Id) SelectedItem = null; },
            () => RefreshCommand.ExecuteAsync(null), "Проект удалён", text => Message = text, (text, undo) => Deleted?.Invoke(text, undo));
        ArchiveProjectCommand = new(ArchiveAsync, _ => CanArchiveSelectedProject);
        AddMemberCommand = new(AddMemberAsync, _ => CanAddMember);
        ChangeMemberRoleCommand = new(ChangeMemberRoleAsync, parameter => CanManageMembers && !MembersSection.IsLoading && parameter is ProjectMemberItemViewModel { SelectedRole: not null } roleMember && Members.Contains(roleMember));
        RemoveMemberCommand = new(RemoveMemberAsync, CanRemoveMember);
    }

    public IReadOnlyList<ProjectItemViewModel> Items
    {
        get => _items;
        private set
        {
            if (!SetProperty(ref _items, value)) return;
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(ProjectCountText));
        }
    }
    public bool HasItems => Items.Count > 0;
    public bool HasMoreProjects => _projectCursor is not null;
    public string ProjectCountText => HasMoreProjects ? $"{Items.Count}+" : Items.Count.ToString();
    public string EmptyProjectsText => _projectSearch is null ? "Проектов пока нет" : "Проекты не найдены";
    public string ProjectSearchText { get => _projectSearchText; set => SetProperty(ref _projectSearchText, value); }
    public IReadOnlyList<ProjectMemberItemViewModel> Members { get => _members; private set => SetProperty(ref _members, value); }
    public IReadOnlyList<TaskItemViewModel> RelatedTasks { get => _relatedTasks; private set { if (SetProperty(ref _relatedTasks, value)) NotifyRelatedTasks(); } }
    public IReadOnlyList<DesktopProjectRoleDto> Roles { get => _roles; private set { if (SetProperty(ref _roles, value)) NewMemberRole = value.FirstOrDefault(role => role.Id == NewMemberRole?.Id) ?? value.FirstOrDefault(); } }
    public ProjectItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (!SetProperty(ref _selectedItem, value)) return;
            CancelDetailSections(); _projectConfirmed = false;
            ResetPeople(); _membersConfirmed = false; Members = [];
            _initialRelatedTasksStarted = false; ResetRelatedTasks();
            SetDetailContext(); IsDetailLoading = false; NotifyCommands();
            if (value is not null && IsActive && _sessionAvailable && _networkAvailable && CanRead)
            {
                var request = OverviewSection.BeginRequest(_activation!.Token);
                _detailRequest = request;
                CurrentDetailsOperation = LoadSelectedDetailsAsync(value, request);
            }
        }
    }
    public ProjectEditorViewModel? Editor { get => _editor; private set { var previous = _editor; if (SetProperty(ref _editor, value)) { if (previous?.ManagerPicker is { } picker) picker.PropertyChanged -= ManagerAccessChanged; previous?.Dispose(); NotifyCommands(); } } }
    public ProjectsScreenState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value)) LoadMoreProjectsCommand.RaiseCanExecuteChanged();
        }
    }
    public string? Message { get => _message; private set => SetProperty(ref _message, value); }
    public bool IsDetailLoading { get => _isDetailLoading; private set { if (SetProperty(ref _isDetailLoading, value)) { AddMemberCommand.RaiseCanExecuteChanged(); NotifyRelatedTasks(); } } }
    public string NewMemberUserId { get => _newMemberUserId; set { if (SetProperty(ref _newMemberUserId, value)) AddMemberCommand.RaiseCanExecuteChanged(); } }
    public DesktopProjectRoleDto? NewMemberRole { get => _newMemberRole; set { if (SetProperty(ref _newMemberRole, value)) AddMemberCommand.RaiseCanExecuteChanged(); } }
    public bool IsActive { get; private set; }
    public bool CanRead => _capabilities.Contains("Project.Read");
    public bool CanCreate => CanWrite("Project.Create");
    public bool CanUpdate => CanWrite("Project.Update");
    public bool CanArchive => CanWrite("Project.Archive");
    public bool CanManageMembers => CanWrite("Project.ManageMembers");
    public string? AccessText => !_sessionAvailable ? "Сессия завершена."
        : !CanRead ? null
        : !_networkAvailable ? "Сервер недоступен · подтверждённые данные только для просмотра."
        : CanCreate || CanUpdate || CanArchive || CanManageMembers ? null : "Проекты доступны только для просмотра. За правом на изменение обратитесь к администратору.";
    public string LastSuccessfulRefreshText => _lastRefresh is null ? "Проекты ещё не обновлялись" : $"Проекты обновлены {_lastRefresh:HH:mm}";
    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand LoadMoreProjectsCommand { get; }
    public AsyncCommand NewProjectCommand { get; }
    public AsyncCommand EditProjectCommand { get; }
    public AsyncCommand SaveProjectCommand { get; }
    public AsyncCommand CancelEditorCommand { get; }
    public event Action<string, Func<System.Threading.Tasks.Task>>? Deleted;
    public string? ProjectDeleteConfirmation => _capabilities.Contains("Project.Restore") ? null : "У вас нет прав на восстановление проекта. Удалить проект?";
    public AsyncCommand DeleteProjectCommand { get; }
    public AsyncCommand ArchiveProjectCommand { get; }
    public AsyncCommand AddMemberCommand { get; }
    public AsyncCommand ChangeMemberRoleCommand { get; }
    public AsyncCommand RemoveMemberCommand { get; }

    public void Activate()
    {
        if (_disposed || IsActive) return;
        IsActive = true; _activation = new(); NotifyCommands();
        Editor?.UpdatePeopleAccess(_capabilities, _sessionAvailable, _networkAvailable);
        if (!CanRead) { State = ProjectsScreenState.Forbidden; Message = "Раздел проектов недоступен для текущей роли."; return; }
        _ = RefreshCommand.ExecuteAsync(cancellationToken: _activation.Token);
    }
    public void Deactivate()
    {
        if (!IsActive) return;
        ResetProjectPagination();
        ++_projectNavigationGeneration;
        CancelDetailSections();
        IsActive = false; IsDetailLoading = false; _activation?.Cancel(); _activation?.Dispose(); _activation = null; NotifyCommands();
        ResetPeople(); Editor?.UpdatePeopleAccess(_capabilities, false, _networkAvailable);
    }

    public async System.Threading.Tasks.Task OpenByIdAsync(Guid id)
    {
        if (!IsActive || !CanRead || !_sessionAvailable || !_networkAvailable || _disposed) return;
        if (Editor is not null) { Message = "Сначала сохраните или закройте открытую форму проекта."; return; }
        var navigation = ++_projectNavigationGeneration;
        var token = _activation?.Token ?? CancellationToken.None;
        var result = await _client.GetProjectAsync(id, token);
        if (token.IsCancellationRequested || navigation != _projectNavigationGeneration ||
            !IsActive || !CanRead || !_sessionAvailable || !_networkAvailable || _disposed) return;
        if (result is DesktopProjectResult<DesktopProjectDto>.Succeeded success && success.Value.Id == id)
        {
            SelectProjectFromDetails(success.Value);
        }
        else
        {
            if (result is DesktopProjectResult<DesktopProjectDto>.Forbidden or DesktopProjectResult<DesktopProjectDto>.NotFound)
                Items = Items.Where(item => item.Id != id).ToArray();
            SelectedItem = null;
            ApplyFailure(result is DesktopProjectResult<DesktopProjectDto>.Succeeded
                ? new DesktopProjectResult<DesktopProjectDto>.MalformedResponse() : result);
        }
    }

    public void UpdateCapabilities(IEnumerable<string>? capabilities)
    {
        _directoryForbidden = false;
        _writesForbidden = false;
        _capabilities.Clear();
        foreach (var capability in capabilities ?? []) _capabilities.Add(capability);
        ResetPeople(); Editor?.UpdatePeopleAccess(_capabilities, _sessionAvailable, _networkAvailable);
        CancelDetailSections();
        ResetRelatedTasks();
        if (!CanRead) { ResetProjectPagination(); ++_projectNavigationGeneration; Items = []; SelectedItem = null; Members = []; Roles = []; }
        if (!CanReadMembers) { Members = []; _membersConfirmed = false; }
        SetDetailContext();
        if (_projectConfirmed) OverviewSection.SetState(_networkAvailable ? ProjectSectionState.Loaded : ProjectSectionState.Offline, true);
        if (CanReadMembers && _membersConfirmed)
            MembersSection.SetState(!_networkAvailable ? ProjectSectionState.Offline : Members.Count == 0 ? ProjectSectionState.Empty : ProjectSectionState.Loaded, true);
        OnPropertyChanged(nameof(CanRead));
        NotifyCommands();
        TryLoadInitialRelatedTasks();
    }

    public void UpdateSessionState(bool available)
    {
        if (_sessionAvailable == available) return;
        _sessionAvailable = available;
        ResetPeople(); Editor?.UpdatePeopleAccess(_capabilities, available, _networkAvailable);
        if (!available)
        {
            _activation?.Cancel(); _detailRequest?.Cancel(); RefreshCommand.Cancel();
            ResetProjectPagination(); ++_projectNavigationGeneration;
            Items = []; SelectedItem = null; Members = []; Roles = []; ResetRelatedTasks();
            State = ProjectsScreenState.SessionEnded;
            Message = "Сессия завершена. Черновик проекта сохранён в форме.";
        }
        else if (IsActive && _activation?.IsCancellationRequested == true)
        { _activation.Dispose(); _activation = new(); ResetRelatedTasks(); }
        NotifyCommands();
    }

    public void UpdateConnectivity(bool available)
    {
        if (_networkAvailable == available) return;
        _networkAvailable = available;
        if (!available)
        {
            LoadMoreProjectsCommand.Cancel();
            ++_projectNavigationGeneration;
            CancelDetailSections();
            foreach (var section in DetailSections.Where(section => section.IsConnected && section.CanRead))
                section.SetState(ProjectSectionState.Offline);
            RelatedTasksState = _sessionAvailable ? ProjectTasksState.Offline : ProjectTasksState.SessionEnded;
        }
        ResetPeople(); Editor?.UpdatePeopleAccess(_capabilities, _sessionAvailable, available);
        if (!available && Editor is not null)
            Editor.SetError("Сервер недоступен. Черновик сохранён в форме и не будет отправлен автоматически.");
        NotifyCommands();
        if (available) TryLoadInitialRelatedTasks();
    }

    private async System.Threading.Tasks.Task RefreshAsync(object? _, CancellationToken cancellationToken)
    {
        ResetProjectPagination();
        var generation = _projectListGeneration;
        var search = string.IsNullOrWhiteSpace(ProjectSearchText) ? null : ProjectSearchText.Trim();
        State = ProjectsScreenState.Loading; Message = null;
        var result = await _client.GetProjectsAsync(cancellationToken: cancellationToken, search: search).ConfigureAwait(true);
        if (!IsProjectPageCurrent(generation, cancellationToken)) return;
        if (result is DesktopProjectResult<DesktopProjectPage>.Succeeded success)
        {
            var selectedId = search == _projectSearch ? SelectedItem?.Id : null;
            _projectSearch = search;
            OnPropertyChanged(nameof(EmptyProjectsText));
            Items = success.Value.Items.DistinctBy(project => project.Id).Select(project => new ProjectItemViewModel(project)).ToArray();
            _lastRefresh = DateTimeOffset.Now; OnPropertyChanged(nameof(LastSuccessfulRefreshText));
            State = Items.Count == 0 ? ProjectsScreenState.Empty : ProjectsScreenState.Loaded;
            UpdateProjectCursor(success.Value);
            SelectedItem = Items.FirstOrDefault(item => item.Id == selectedId);
            if (SelectedItem is null && selectedId is { } id)
            {
                var navigation = _projectNavigationGeneration;
                var details = await _client.GetProjectAsync(id, cancellationToken).ConfigureAwait(true);
                if (!IsProjectPageCurrent(generation, cancellationToken) || navigation != _projectNavigationGeneration || SelectedItem is not null) return;
                if (details is DesktopProjectResult<DesktopProjectDto>.Succeeded project &&
                    project.Value.Id == id && project.Value.LifecycleState == "active")
                    SelectProjectFromDetails(project.Value);
                else if (details is DesktopProjectResult<DesktopProjectDto>.AuthenticationFailure)
                { ApplyFailure(details); return; }
            }
            SelectedItem ??= Items.FirstOrDefault();
        }
        else
        {
            ApplyFailure(result);
            if (result is DesktopProjectResult<DesktopProjectPage>.Forbidden)
            { Items = []; SelectedItem = null; Members = []; Roles = []; }
        }
    }

    private async System.Threading.Tasks.Task LoadMoreProjectsAsync(object? _, CancellationToken cancellationToken)
    {
        if (_projectCursor is not { } cursor) return;
        var generation = _projectListGeneration;
        var result = await _client.GetProjectsAsync(cursor, cancellationToken, _projectSearch).ConfigureAwait(true);
        if (!IsProjectPageCurrent(generation, cancellationToken)) return;
        if (result is DesktopProjectResult<DesktopProjectPage>.Succeeded success)
        {
            var selection = SelectedItem;
            Items = Items.Concat(success.Value.Items.Select(project => new ProjectItemViewModel(project)))
                .DistinctBy(item => item.Id).OrderBy(item => item.Id).ToArray();
            SelectedItem = selection ?? Items.FirstOrDefault();
            State = Items.Count == 0 ? ProjectsScreenState.Empty : ProjectsScreenState.Loaded;
            Message = null;
            UpdateProjectCursor(success.Value);
        }
        else
        {
            ApplyFailure(result);
            if (result is DesktopProjectResult<DesktopProjectPage>.Forbidden)
            { ResetProjectPagination(); Items = []; SelectedItem = null; Members = []; Roles = []; }
        }
    }

    private bool IsProjectPageCurrent(long generation, CancellationToken token) =>
        generation == _projectListGeneration && !token.IsCancellationRequested && IsActive && _sessionAvailable && CanRead;

    private void ResetProjectPagination()
    {
        ++_projectListGeneration;
        LoadMoreProjectsCommand.Cancel();
        _projectCursors.Clear();
        SetProjectCursor(null);
    }

    private void UpdateProjectCursor(DesktopProjectPage page)
    {
        if (!page.HasMore) SetProjectCursor(null);
        else if (page.NextCursor is { Length: > 0 } cursor && _projectCursors.Add(cursor)) SetProjectCursor(cursor);
        else
        {
            SetProjectCursor(null);
            Message = "Не удалось продолжить список проектов. Обновите раздел.";
        }
    }

    private void SetProjectCursor(string? cursor)
    {
        _projectCursor = cursor;
        OnPropertyChanged(nameof(HasMoreProjects));
        OnPropertyChanged(nameof(ProjectCountText));
        LoadMoreProjectsCommand.RaiseCanExecuteChanged();
    }

    private void SelectProjectFromDetails(DesktopProjectDto project)
    {
        var item = new ProjectItemViewModel(project);
        Items = Items.Any(existing => existing.Id == item.Id)
            ? Items.Select(existing => existing.Id == item.Id ? item : existing).ToArray()
            : Items.Append(item).OrderBy(existing => existing.Id).ToArray();
        State = ProjectsScreenState.Loaded;
        Message = null;
        SelectedItem = item;
    }

    private async System.Threading.Tasks.Task LoadSelectedDetailsAsync(ProjectItemViewModel item, CancellationTokenSource request)
    {
        using (request)
        {
            try { await LoadDetailsAsync(item, request.Token); }
            finally { OverviewSection.FinishRequest(request); if (ReferenceEquals(_detailRequest, request)) _detailRequest = null; }
        }
    }

    private async System.Threading.Tasks.Task LoadDetailsAsync(ProjectItemViewModel item, CancellationToken cancellationToken)
    {
        bool Current() => !cancellationToken.IsCancellationRequested && ReferenceEquals(SelectedItem, item)
            && IsActive && _sessionAvailable && CanRead && !_disposed;
        IsDetailLoading = true;
        try
        {
            var projectResult = await _client.GetProjectAsync(item.Id, cancellationToken).ConfigureAwait(true);
            if (!Current()) return;
            if (projectResult is DesktopProjectResult<DesktopProjectDto>.Succeeded project)
            {
                if (project.Value.Id != item.Id || project.Value.OrganizationId != item.Source.OrganizationId)
                {
                    OverviewSection.SetState(ProjectSectionState.Error, false);
                    State = ProjectsScreenState.Failed; Message = "Не удалось подтвердить контекст проекта.";
                    return;
                }
                item.Replace(project.Value); _projectConfirmed = true;
                OverviewSection.SetState(ProjectSectionState.Loaded, true);
                ConfigureFiles(); ConfigureContacts();
                NotifyHistory();
                if (_historyExpanded && CanLoadHistory) _ = StartHistoryLoad(true);
                if (_contactsExpanded && Contacts is not null) _ = StartContactsLoad();
                if (_filesExpanded && Files is not null) _ = StartFilesLoad();
            }
            else
            {
                OverviewSection.SetState(projectResult is DesktopProjectResult<DesktopProjectDto>.ServerUnavailable
                    ? ProjectSectionState.ServerUnavailable : ProjectSectionState.Error);
                ApplyFailure(projectResult);
                if (projectResult is DesktopProjectResult<DesktopProjectDto>.Forbidden or DesktopProjectResult<DesktopProjectDto>.NotFound)
                { Items = Items.Where(candidate => candidate.Id != item.Id).ToArray(); SelectedItem = null; }
                return;
            }
            // Related sections must not hold overview loading or block the existing task command.
            IsDetailLoading = false;
            TryLoadInitialRelatedTasks();
            ReloadMembersCommand.RaiseCanExecuteChanged();
            if (CanReadMembers) await LoadMembersSectionAsync(item, cancellationToken);
            else
            {
                try { await ResolvePeopleAsync(item, cancellationToken); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
                catch (Exception) { /* Optional names never invalidate confirmed project data. */ }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            if (Current())
            {
                State = ProjectsScreenState.Failed;
                Message = "Не удалось загрузить сведения о проекте. Повторите обновление.";
                OverviewSection.SetState(ProjectSectionState.Error);
            }
        }
        finally { if (Current()) IsDetailLoading = false; }
    }

    private async System.Threading.Tasks.Task SaveAsync(object? _, CancellationToken cancellationToken)
    {
        var editor = Editor; if (editor is null || !editor.TryBuild(out var draft)) return;
        if (editor.UsesManagerPicker && draft.ManagerUserId is { } manager && editor.ManagerPicker is { } picker)
        {
            await picker.PreselectAsync(manager, cancellationToken);
            if (!ReferenceEquals(Editor, editor) || !(editor.Source is null ? CanCreate : CanUpdate)) return;
            if (picker.SelectedUserAccountId != manager) { editor.SetError(picker.StatusText); return; }
            if (!editor.TryBuild(out draft)) return;
        }
        DesktopProjectResult<DesktopProjectDto> result = editor.Source is null
            ? await _closeOperations.TrackAsync(() => _client.CreateProjectAsync(draft, Guid.NewGuid().ToString("D"), cancellationToken)).ConfigureAwait(true)
            : await _closeOperations.TrackAsync(() => _client.UpdateProjectAsync(editor.Source.Id, editor.Source.Version, draft, cancellationToken)).ConfigureAwait(true);
        if (!ReferenceEquals(Editor, editor) || !_sessionAvailable || !IsActive
            || !(editor.Source is null ? CanCreate : CanUpdate)) return;
        if (result is DesktopProjectResult<DesktopProjectDto>.Succeeded success)
        {
            Upsert(success.Value); Editor = null; Message = "Проект сохранён сервером.";
            if (SelectedItem is { } saved) await ResolvePeopleAsync(saved, cancellationToken);
        }
        else if (result is DesktopProjectResult<DesktopProjectDto>.ValidationFailure validation) editor.SetError(validation.Message);
        else if (result is DesktopProjectResult<DesktopProjectDto>.VersionConflict)
        {
            var latest = await _client.GetProjectAsync(editor.Source!.Id, cancellationToken).ConfigureAwait(true);
            if (!ReferenceEquals(Editor, editor) || !CanUpdate || !IsActive) return;
            if (latest is DesktopProjectResult<DesktopProjectDto>.Succeeded current)
            {
                editor.RebaseSource(current.Value);
                Upsert(current.Value);
                editor.SetError("Проект изменён другим пользователем. Серверная версия обновлена, ваш черновик сохранён. Проверьте поля и нажмите «Сохранить» повторно.");
            }
            else
            {
                editor.SetError("Проект изменён другим пользователем. Ваш черновик сохранён; восстановите связь или доступ и повторите обновление.");
                ApplyFailure(latest);
            }
        }
        else ApplyFailure(result);
    }

    private async System.Threading.Tasks.Task ArchiveAsync(object? _, CancellationToken cancellationToken)
    {
        var item = SelectedItem; if (item is null || !CanArchiveSelectedProject || cancellationToken.IsCancellationRequested) return;
        var source = item.Source; var generation = _confirmationGeneration; var peopleGeneration = _peopleGeneration;
        if (!ConfirmAction("Архивировать проект?", $"Проект „{source.Name}“ будет перемещён в архив.", "Архивировать")) return;
        if (!ConfirmationIsCurrent(item, source, generation, peopleGeneration, cancellationToken) || !CanArchiveSelectedProject) return;
        var result = await _closeOperations.TrackAsync(() => _client.ArchiveProjectAsync(source.Id, source.Version, Guid.NewGuid().ToString("D"), cancellationToken)).ConfigureAwait(true);
        if (!ReferenceEquals(SelectedItem, item) || !_sessionAvailable || !CanArchive || !IsActive) return;
        if (result is DesktopProjectResult<DesktopProjectDto>.Succeeded) { Items = Items.Where(candidate => candidate.Id != item.Id).ToArray(); SelectedItem = Items.FirstOrDefault(); State = Items.Count == 0 ? ProjectsScreenState.Empty : ProjectsScreenState.Loaded; Message = "Завершённый проект перемещён в архив."; }
        else ApplyFailure(result);
    }

    private async System.Threading.Tasks.Task AddMemberAsync(object? _, CancellationToken cancellationToken)
    {
        var item = SelectedItem; var role = NewMemberRole;
        var user = NewMemberAccountId;
        if (!CanAddMember || item is null || role is null || user is null) return;
        var picker = MemberPicker; var generation = _peopleGeneration;
        if (UsesEmployeePicker && picker is not null)
        {
            await picker.PreselectAsync(user.Value, cancellationToken);
            if (generation != _peopleGeneration || !ReferenceEquals(SelectedItem, item) || !CanManageMembers) return;
            if (picker.SelectedUserAccountId != user) { Message = picker.StatusText; return; }
        }
        if (cancellationToken.IsCancellationRequested || !CanAddMember
            || NewMemberAccountId != user || NewMemberRole?.Id != role.Id) return;
        var result = await _closeOperations.TrackAsync(() => _client.AddMemberAsync(item.Id, item.Source.Version, user.Value, role.Id, Guid.NewGuid().ToString("D"), cancellationToken)).ConfigureAwait(true);
        if (generation != _peopleGeneration || !ReferenceEquals(SelectedItem, item) || !_sessionAvailable) return;
        if (result is DesktopProjectResult<DesktopProjectMemberDto>.Succeeded success)
        { AdvanceVersion(item, success.EntityVersion); NewMemberUserId = string.Empty; ResetPeople(); await ReloadMembersAsync(item, cancellationToken); }
        else ApplyFailure(result);
    }

    private async System.Threading.Tasks.Task ChangeMemberRoleAsync(object? parameter, CancellationToken cancellationToken)
    {
        var item = SelectedItem; if (item is null || parameter is not ProjectMemberItemViewModel { SelectedRole: not null } member) return;
        var result = await _closeOperations.TrackAsync(() => _client.ChangeMemberRoleAsync(item.Id, item.Source.Version, member.UserAccountId, member.SelectedRole.Id, Guid.NewGuid().ToString("D"), cancellationToken)).ConfigureAwait(true);
        if (!ReferenceEquals(SelectedItem, item) || !_sessionAvailable || !CanManageMembers || !IsActive) return;
        if (result is DesktopProjectResult<DesktopProjectMemberDto>.Succeeded success)
        { AdvanceVersion(item, success.EntityVersion); await ReloadMembersAsync(item, cancellationToken); Message = "Роль участника изменена."; }
        else ApplyFailure(result);
    }

    private async System.Threading.Tasks.Task RemoveMemberAsync(object? parameter, CancellationToken cancellationToken)
    {
        var item = SelectedItem; if (item is null || parameter is not ProjectMemberItemViewModel member || !CanRemoveMember(member) || cancellationToken.IsCancellationRequested) return;
        var source = item.Source; var userId = member.UserAccountId;
        var generation = _confirmationGeneration; var peopleGeneration = _peopleGeneration;
        // The UUID remains unambiguous even when User.Read does not expose a name.
        var participant = _capabilities.Contains("User.Read") ? $"{member.UserText} ({userId:D})" : userId.ToString("D");
        if (!ConfirmAction("Исключить участника из проекта?", $"Участник „{participant}“ будет исключён из проекта „{source.Name}“. Учётная запись сотрудника не удаляется.", "Исключить")) return;
        if (!ConfirmationIsCurrent(item, source, generation, peopleGeneration, cancellationToken)
            || member.UserAccountId != userId || !CanRemoveMember(member)) return;
        var result = await _closeOperations.TrackAsync(() => _client.RemoveMemberAsync(source.Id, source.Version, userId, cancellationToken)).ConfigureAwait(true);
        if (!ReferenceEquals(SelectedItem, item) || !_sessionAvailable || !CanManageMembers || !IsActive) return;
        if (result is DesktopProjectResult<DesktopProjectDto>.Succeeded success)
        { AdvanceVersion(item, success.EntityVersion); await ReloadMembersAsync(item, cancellationToken); Message = "Участник исключён из проекта."; }
        else ApplyFailure(result);
    }

    private async System.Threading.Tasks.Task ReloadMembersAsync(ProjectItemViewModel item, CancellationToken cancellationToken)
    {
        await LoadMembersSectionAsync(item, cancellationToken);
    }

    private bool CanArchiveSelectedProject => CanArchive && _projectConfirmed && !IsDetailLoading
        && OverviewSection.State == ProjectSectionState.Loaded && SelectedItem?.Source.Status == DesktopProjectStatus.Completed;

    private bool CanRemoveMember(object? parameter) => CanManageMembers && _projectConfirmed && _membersConfirmed
        && !IsDetailLoading && MembersSection.State is ProjectSectionState.Loaded or ProjectSectionState.PartialAccess
        && parameter is ProjectMemberItemViewModel member && Members.Contains(member)
        && member.UserAccountId != SelectedItem?.Source.OwnerUserId;

    private bool ConfirmationIsCurrent(ProjectItemViewModel item, DesktopProjectDto source, long generation,
        long peopleGeneration, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested && !_disposed && IsActive && _sessionAvailable && _networkAvailable
        && generation == _confirmationGeneration && peopleGeneration == _peopleGeneration
        && ReferenceEquals(SelectedItem, item) && ReferenceEquals(item.Source, source)
        && item.Id == source.Id && item.Source.Version == source.Version && _projectConfirmed;

    private void AdvanceVersion(ProjectItemViewModel item, long? version)
    { if (version is > 0) item.Replace(item.Source with { Version = version.Value }); }
    private void Upsert(DesktopProjectDto project)
    {
        var existing = Items.FirstOrDefault(item => item.Id == project.Id);
        if (existing is null) { existing = new(project); Items = new[] { existing }.Concat(Items).ToArray(); }
        else existing.Replace(project);
        SelectedItem = existing; State = ProjectsScreenState.Loaded;
    }
    private void ApplyFailure<T>(DesktopProjectResult<T> result) where T : class
    {
        switch (result)
        {
            case DesktopProjectResult<T>.AuthenticationFailure: UpdateSessionState(false); Message = "Сессия завершена. Выполните вход снова."; break;
            case DesktopProjectResult<T>.Forbidden: ResetRelatedTasks(); RelatedTasksState = ProjectTasksState.Forbidden; _projectConfirmed = false; _writesForbidden = true; ResetPeople(); NotifyCommands(); State = ProjectsScreenState.Forbidden; Message = "Права на проекты изменились. Действие недоступно."; break;
            case DesktopProjectResult<T>.VersionConflict: Message = "Данные проекта изменились. Обновите раздел и повторите действие."; break;
            case DesktopProjectResult<T>.ValidationFailure validation: Message = validation.Message; break;
            case DesktopProjectResult<T>.InvalidState: Message = "Текущее состояние проекта не допускает это действие."; break;
            case DesktopProjectResult<T>.NotFound: ResetRelatedTasks(); _projectConfirmed = false; Message = "Проект или участник больше не доступен."; break;
            default: State = ProjectsScreenState.Failed; Message = "Не удалось получить подтверждённые данные проектов."; break;
        }
    }
    private void NotifyCommands()
    {
        ConfigureFiles(); ConfigureContacts(); NotifyHistory();
        NotifyRelatedTasks(); ReloadMembersCommand?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(IsActive)); OnPropertyChanged(nameof(CanCreate)); OnPropertyChanged(nameof(CanUpdate));
        OnPropertyChanged(nameof(CanArchive)); OnPropertyChanged(nameof(CanManageMembers)); OnPropertyChanged(nameof(AccessText));
        foreach (var command in new[] { RefreshCommand, LoadMoreProjectsCommand, NewProjectCommand, EditProjectCommand, SaveProjectCommand, CancelEditorCommand, DeleteProjectCommand, ArchiveProjectCommand, AddMemberCommand, ChangeMemberRoleCommand, RemoveMemberCommand }) command.RaiseCanExecuteChanged();
    }

    private bool CanWrite(string capability) => !_writesForbidden && IsActive && _sessionAvailable && _networkAvailable
        && CanRead && _capabilities.Contains(capability);
    public void Dispose()
    {
        if (_disposed) return; _disposed = true; Deactivate();
        LoadRelatedTasksCommand.Dispose(); ReloadMembersCommand.Dispose();
        RefreshHistoryCommand.Dispose(); MoreHistoryCommand.Dispose();
        if (Files is not null)
        {
            Files.VersionConfirmed -= LinksVersionConfirmed; Files.SessionExpired -= LinksSessionExpired; Files.Dispose();
        }
        if (Contacts is not null)
        {
            Contacts.VersionConfirmed -= LinksVersionConfirmed; Contacts.SessionExpired -= LinksSessionExpired; Contacts.Dispose();
        }
        MemberPicker?.Dispose(); Editor?.Dispose();
        foreach (var command in new[] { RefreshCommand, LoadMoreProjectsCommand, NewProjectCommand, EditProjectCommand, SaveProjectCommand, CancelEditorCommand, DeleteProjectCommand, ArchiveProjectCommand, AddMemberCommand, ChangeMemberRoleCommand, RemoveMemberCommand }) command.Dispose();
    }
}
