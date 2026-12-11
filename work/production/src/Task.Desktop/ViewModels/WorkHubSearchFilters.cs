using System.ComponentModel;
using Task.Desktop.Administration;
using Task.Desktop.Projects;
using Task.Desktop.Work;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.ViewModels;

public sealed record SearchValueChoice(Guid Id, string Name);

public sealed partial class WorkHubViewModel
{
    private IDesktopProjectsApiClient? _searchProjects;
    private CancellationTokenSource? _filterValuesRequest;
    private long _filterAccessGeneration;
    private string? _projectChoiceCursor, _contactChoiceCursor;
    private readonly HashSet<string> _projectChoiceCursors = [], _contactChoiceCursors = [];
    private IReadOnlyList<SearchValueChoice> _searchProjectChoices = [], _searchContactChoices = [];
    private SearchValueChoice? _searchProject, _searchContact;
    private DateTime? _searchFromDate, _searchToDate;
    private bool? _searchHasFiles;
    private string _searchLifecycleFilter = "Все состояния";
    private bool _resettingFilters;
    private string? _searchFilterValuesMessage;
    public EmployeePickerViewModel? SearchEmployeePicker { get; private set; }
    public AsyncCommand LoadSearchFilterValuesCommand { get; private set; } = null!;
    public AsyncCommand ResetSearchFiltersCommand { get; private set; } = null!;
    public AsyncTask PendingFilterSearch { get; private set; } = AsyncTask.CompletedTask;
    public bool ShowCorporateSearchFilters => !IsPersonal;
    public bool CanChooseSearchProject => !IsPersonal && _sessionAvailable && _networkAvailable && CanSearch && Has("Project.Read") && _searchProjects is not null;
    public bool CanChooseSearchContact => !IsPersonal && _sessionAvailable && _networkAvailable && CanSearch && Has("Contact.Read");
    public bool CanChooseSearchEmployee => !IsPersonal && _sessionAvailable && _networkAvailable && CanSearch && Has("User.Read") && SearchEmployeePicker is not null;
    public IReadOnlyList<SearchValueChoice> SearchProjectChoices { get => _searchProjectChoices; private set => SetProperty(ref _searchProjectChoices, value); }
    public IReadOnlyList<SearchValueChoice> SearchContactChoices { get => _searchContactChoices; private set => SetProperty(ref _searchContactChoices, value); }
    public SearchValueChoice? SearchProject { get => _searchProject; set { if (value is not null && (!CanChooseSearchProject || !SearchProjectChoices.Contains(value))) return; if (SetProperty(ref _searchProject, value)) ApplySearchFilterControls(); } }
    public SearchValueChoice? SearchContact { get => _searchContact; set { if (value is not null && (!CanChooseSearchContact || !SearchContactChoices.Contains(value))) return; if (SetProperty(ref _searchContact, value)) ApplySearchFilterControls(); } }
    public DateTime? SearchFromDate { get => _searchFromDate; set { if (SetProperty(ref _searchFromDate, value)) ApplySearchFilterControls(); } }
    public DateTime? SearchToDate { get => _searchToDate; set { if (SetProperty(ref _searchToDate, value)) ApplySearchFilterControls(); } }
    public bool? SearchHasFiles { get => _searchHasFiles; set { if (SetProperty(ref _searchHasFiles, value)) ApplySearchFilterControls(); } }
    public IReadOnlyList<string> SearchLifecycleFilters { get; } = ["Все состояния", "Без конечного статуса", "Завершены / отменены / неактивны"];
    public string SearchLifecycleFilter { get => _searchLifecycleFilter; set { if (SearchLifecycleFilters.Contains(value) && SetProperty(ref _searchLifecycleFilter, value)) ApplySearchFilterControls(); } }
    public string? SearchFilterValuesMessage { get => _searchFilterValuesMessage; private set => SetProperty(ref _searchFilterValuesMessage, value); }
    public string? SearchFilterError
    {
        get
        {
            if (SearchFromDate?.Date > SearchToDate?.Date) return "Начало периода не может быть позже окончания.";
            foreach (var day in new[] { SearchFromDate, SearchToDate })
                if (day is { } date && (date.Date == DateTime.MaxValue.Date || TimeZoneInfo.Local.IsInvalidTime(date.Date) || TimeZoneInfo.Local.IsInvalidTime(date.Date.AddDays(1))))
                    return "Граница суток недоступна в местном часовом поясе. Выберите другую дату.";
            return SearchFilters.Serialize(out _);
        }
    }
    public string SearchAppliedFiltersText => "Применены: " + string.Join(" · ", new[]
    {
        SearchTypeFilter != "Все" ? SearchTypeFilter : null,
        SearchLifecycleFilter != "Все состояния" ? SearchLifecycleFilter : null,
        SearchProject is { } project ? "Проект: " + project.Name : null,
        SearchContact is { } contact ? "Контрагент: " + contact.Name : null,
        SearchEmployeePicker?.SelectedEmployee is { } user ? "Пользователь: " + user.DisplayName : null,
        SearchFromDate is { } from ? $"С {from:d}" : null,
        SearchToDate is { } to ? $"По {to:d}" : null,
        SearchHasFiles is { } files ? files ? "Есть доступные файлы" : "Без доступных файлов" : null,
    }.Where(text => text is not null).DefaultIfEmpty("без дополнительных ограничений"));

    private void InitializeSearchFilters(IDesktopProjectsApiClient? projects, IDesktopEmployeeDirectory? directory)
    {
        _searchProjects = projects;
        if (!IsPersonal && directory is not null)
        {
            SearchEmployeePicker = new(directory, CanSearch ? _capabilities : [], activeOnly: false);
            SearchEmployeePicker.PropertyChanged += SearchEmployeeChanged;
        }
        LoadSearchFilterValuesCommand = new(LoadSearchFilterValuesAsync, _ => CanChooseSearchProject || CanChooseSearchContact);
        ResetSearchFiltersCommand = new((_, _) => { ResetSearchFilterControls(); return AsyncTask.CompletedTask; });
    }

    private void SearchEmployeeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(EmployeePickerViewModel.SelectedUserAccountId)) ApplySearchFilterControls();
        if (args.PropertyName == nameof(EmployeePickerViewModel.State) && SearchEmployeePicker?.State == EmployeePickerState.AuthenticationRequired)
            UpdateSessionState(false);
    }

    private void ApplySearchFilterControls()
    {
        if (_resettingFilters || IsPersonal) return;
        // The server's upper date boundary is inclusive. Convert each local midnight separately for DST.
        DateTimeOffset? Boundary(DateTime? value, bool end)
        {
            if (value is not { } date || date.Date == DateTime.MaxValue.Date || TimeZoneInfo.Local.IsInvalidTime(date.Date)) return null;
            var local = DateTime.SpecifyKind(end ? date.Date.AddDays(1) : date.Date, DateTimeKind.Unspecified);
            if (TimeZoneInfo.Local.IsInvalidTime(local)) return null;
            var utc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, TimeZoneInfo.Local));
            return end ? utc.AddTicks(-10) : utc;
        }
        var types = SearchTypeFilter switch
        {
            "Задачи" => new[] { DesktopSearchType.Task, DesktopSearchType.CalendarEvent },
            "Проекты" => [DesktopSearchType.Project],
            "Файлы" => [DesktopSearchType.CatalogItem, DesktopSearchType.FileLocation],
            "CRM" => [DesktopSearchType.Contact, DesktopSearchType.Company, DesktopSearchType.Interaction],
            "Сотрудники" => [DesktopSearchType.EmployeeProfile],
            _ => Array.Empty<DesktopSearchType>(),
        };
        SearchFilters = new(types: types, projectIds: SearchProject is { } project ? [project.Id] : [],
            contactIds: SearchContact is { } contact ? [contact.Id] : [],
            userIds: SearchEmployeePicker?.SelectedUserAccountId is { } user ? [user] : [],
            from: Boundary(SearchFromDate, false), to: Boundary(SearchToDate, true), hasFiles: SearchHasFiles,
            lifecycle: SearchLifecycleFilter switch
            {
                "Без конечного статуса" => [DesktopSearchLifecycle.Active],
                "Завершены / отменены / неактивны" => [DesktopSearchLifecycle.Completed],
                _ => [],
            });
        OnPropertyChanged(nameof(SearchFilterError)); OnPropertyChanged(nameof(SearchAppliedFiltersText));
        SearchCommand.RaiseCanExecuteChanged();
        if (!_paletteSearchActive) QueueFilteredSearch();
    }

    private void QueueFilteredSearch()
    {
        InvalidateSearch();
        if (SearchFilterError is not null) { SearchMessage = SearchFilterError; return; }
        if (_disposed || !_sessionAvailable || !_networkAvailable || !CanSearch || SearchQuery.Trim().Length is < 2 or > 200) return;
        IsSearchLoading = true;
        PendingFilterSearch = DebounceSearchAsync();
    }

    private void ResetSearchFilterControls(bool search = true)
    {
        _resettingFilters = true;
        SearchProject = null; SearchContact = null; SearchFromDate = null; SearchToDate = null; SearchHasFiles = null;
        SearchEmployeePicker?.ClearSelection(); SearchTypeFilter = "Все"; SearchLifecycleFilter = "Все состояния";
        _resettingFilters = false;
        if (search) ApplySearchFilterControls();
        else { _searchFilters = DesktopSearchFilters.Empty; OnPropertyChanged(nameof(SearchFilters)); OnPropertyChanged(nameof(SearchFilterError)); OnPropertyChanged(nameof(SearchAppliedFiltersText)); }
    }

    private void UpdateSearchFilterConnectivity()
    {
        ++_filterAccessGeneration; _filterValuesRequest?.Cancel();
        SearchEmployeePicker?.Cancel();
        foreach (var name in new[] { nameof(CanChooseSearchProject), nameof(CanChooseSearchContact), nameof(CanChooseSearchEmployee) }) OnPropertyChanged(name);
        LoadSearchFilterValuesCommand.RaiseCanExecuteChanged();
    }

    private void ResetSearchFilterAccess()
    {
        ++_filterAccessGeneration; _filterValuesRequest?.Cancel();
        InvalidateSearch();
        SearchProjectChoices = []; SearchContactChoices = [];
        _projectChoiceCursor = null; _contactChoiceCursor = null;
        _projectChoiceCursors.Clear(); _contactChoiceCursors.Clear();
        _resettingFilters = true;
        SearchEmployeePicker?.UpdateAccess(!IsPersonal && CanSearch ? _capabilities : [], _sessionAvailable, _networkAvailable);
        _resettingFilters = false;
        ResetSearchFilterControls(false);
        SearchFilterValuesMessage = null;
        foreach (var name in new[] { nameof(CanChooseSearchProject), nameof(CanChooseSearchContact), nameof(CanChooseSearchEmployee) }) OnPropertyChanged(name);
        LoadSearchFilterValuesCommand.RaiseCanExecuteChanged();
    }

    private async AsyncTask LoadSearchFilterValuesAsync(object? _, CancellationToken ct)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _filterValuesRequest = request;
        var generation = _filterAccessGeneration;
        bool Current() => !_disposed && generation == _filterAccessGeneration && !request.IsCancellationRequested;
        var messages = new List<string>();
        try
        {
            if (CanChooseSearchProject)
            {
                var result = await _searchProjects!.GetProjectsAsync(_projectChoiceCursor, request.Token);
                if (!Current()) return;
                if (result is DesktopProjectResult<DesktopProjectPage>.Succeeded page)
                {
                    SearchProjectChoices = SearchProjectChoices.Concat(page.Value.Items.Where(p => p.LifecycleState == "active").Select(p => new SearchValueChoice(p.Id, p.Name))).DistinctBy(p => p.Id).ToArray();
                    _projectChoiceCursor = page.Value.NextCursor;
                    if (_projectChoiceCursor is not null && !_projectChoiceCursors.Add(_projectChoiceCursor)) { _projectChoiceCursor = null; messages.Add("Сервер повторил страницу проектов."); }
                    if (_projectChoiceCursor is not null) messages.Add("Доступны ещё проекты — нажмите загрузку повторно.");
                }
                else if (result is DesktopProjectResult<DesktopProjectPage>.AuthenticationFailure) { UpdateSessionState(false); return; }
                else
                {
                    if (result is DesktopProjectResult<DesktopProjectPage>.Forbidden) { SearchProject = null; SearchProjectChoices = []; }
                    messages.Add(result is DesktopProjectResult<DesktopProjectPage>.Forbidden ? "Проекты недоступны: требуется Project.Read и доступ к объектам." : "Не удалось загрузить проекты. Повторите загрузку.");
                }
            }
            else messages.Add("Выбор проекта недоступен без Project.Read и источника проектов.");
            if (CanChooseSearchContact)
            {
                var result = await _client.GetContactsAsync(_contactChoiceCursor, request.Token);
                if (!Current()) return;
                if (result is DesktopWorkResult<IReadOnlyList<DesktopContact>>.Succeeded page)
                {
                    SearchContactChoices = SearchContactChoices.Concat(page.Value.Where(p => p.LifecycleState == "active").Select(p => new SearchValueChoice(p.Id, p.DisplayName))).DistinctBy(p => p.Id).ToArray();
                    _contactChoiceCursor = page.NextCursor;
                    if (_contactChoiceCursor is not null && !_contactChoiceCursors.Add(_contactChoiceCursor)) { _contactChoiceCursor = null; messages.Add("Сервер повторил страницу контрагентов."); }
                    if (_contactChoiceCursor is not null) messages.Add("Доступны ещё контрагенты — нажмите загрузку повторно.");
                }
                else if (result is DesktopWorkResult<IReadOnlyList<DesktopContact>>.AuthenticationFailure) { UpdateSessionState(false); return; }
                else
                {
                    if (result is DesktopWorkResult<IReadOnlyList<DesktopContact>>.Forbidden) { SearchContact = null; SearchContactChoices = []; }
                    messages.Add(result is DesktopWorkResult<IReadOnlyList<DesktopContact>>.Forbidden ? "Контрагенты недоступны (Contact.Read)." : "Не удалось загрузить контрагентов. Повторите загрузку.");
                }
            }
            if (Current()) SearchFilterValuesMessage = messages.Count > 0 ? string.Join(" ", messages) : "Доступные проекты и контрагенты загружены.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception) { if (Current()) SearchFilterValuesMessage = "Справочники недоступны. Повторите загрузку; остальные фильтры доступны."; }
        finally { if (ReferenceEquals(_filterValuesRequest, request)) _filterValuesRequest = null; }
    }

    private void DisposeSearchFilters()
    {
        ++_filterAccessGeneration; _filterValuesRequest?.Cancel();
        if (SearchEmployeePicker is not null) { SearchEmployeePicker.PropertyChanged -= SearchEmployeeChanged; SearchEmployeePicker.Dispose(); }
        LoadSearchFilterValuesCommand.Dispose(); ResetSearchFiltersCommand.Dispose();
    }
}
