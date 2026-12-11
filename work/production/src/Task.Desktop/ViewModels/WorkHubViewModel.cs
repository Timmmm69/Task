using Task.Desktop.Work;

namespace Task.Desktop.ViewModels;

public enum WorkHubArea { Catalog, Contacts, Search, Notifications, Archive, Trash, Settings }
public enum WorkHubFeedbackKind { None, Info, Success, Warning, Error }

public sealed record DesktopSearchHit(DesktopSearchResult Source, string TitlePrefix, string TitleMatch, string TitleSuffix)
{
    public string ObjectType => Source.ObjectType;
    public string TypeLabel => Source.TypeLabel;
    public bool HasDestination => MainWindowViewModel.WorkObjectRoute(ObjectType) is not null
        && (ObjectType != "file_location" || Source.ParentObjectId is not null);
    public string GroupLabel => Source.GroupLabel;
    public string Title => Source.Title;
    public DateTimeOffset UpdatedAt => Source.UpdatedAt;
}

public sealed record DesktopSearchGroup(string Title, IReadOnlyList<DesktopSearchHit> Items);
public sealed record CatalogItemTypeChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class WorkHubViewModel : ViewModelBase, IDisposable
{
    private readonly Infrastructure.ClosePendingOperations _closeOperations = new();
    internal bool HasUnconfirmedMutation => _closeOperations.HasPending;

    private readonly IDesktopWorkApiClient _client;
    private readonly IFileAccessAdapter _files;
    private readonly HashSet<string> _capabilities;
    private CancellationTokenSource? _activation;
    private WorkHubArea _area;
    private IReadOnlyList<DesktopCatalogItem> _catalog = [];
    private IReadOnlyList<DesktopContact> _contacts = [];
    private IReadOnlyList<DesktopSearchResult> _searchResults = [];
    private IReadOnlyList<DesktopNotification> _notifications = [];
    private IReadOnlyList<DesktopLifecycleItem> _lifecycleItems = [];
    private CatalogNodeViewModel? _selectedCatalogItem;
    private DesktopNotification? _selectedNotification;
    private DesktopLifecycleItem? _selectedLifecycleItem;
    private DesktopSearchHit? _selectedSearchHit;
    private DesktopUserSettings? _userSettings;
    private DesktopNotificationPreferences? _notificationPreferences;
    private DesktopOrganizationSettings? _organizationSettings;
    private string _searchQuery = string.Empty;
    private string _searchTypeFilter = "Все";
    private string _notificationFilter = "Непрочитанные";
    private string _lifecycleQuery = string.Empty;
    private string _lifecycleTypeFilter = "Все типы";
    private string _newItemName = string.Empty;
    private string _newItemPath = string.Empty;
    private string _newContactFirstName = string.Empty;
    private string _newContactLastName = string.Empty;
    private string _newContactDisplayName = string.Empty;
    private string _userLanguage = "ru-RU";
    private string _userTimeFormat = "24h";
    private string _userWorkdayStart = "09:00:00";
    private string _userWorkdayEnd = "18:00:00";
    private int _defaultTaskDurationMinutes = 60;
    private int _defaultReminderOffsetMinutes = 15;
    private string _dateOnlyReminderTime = "09:00";
    private bool _autostartEnabled = true;
    private bool _allowLocalPaths = true;
    private bool _confirmCatalogDelete = true;
    private string _missingFileBehavior = "show_actions";
    private bool _notificationsEnabled = true;
    private bool _desktopNotificationsEnabled = true;
    private bool _notificationSoundEnabled = true;
    private int _defaultSnoozeMinutes = 15;
    private int _trashRetentionDays = 30;
    private int _historyRetentionDays = 1095;
    private int _changeFeedRetentionDays = 90;
    private int _recurrenceHorizonDays = 90;
    private string? _message;
    private WorkHubFeedbackKind _feedbackKind;
    private int _operationDepth;
    private DateTimeOffset? _lastRefresh;
    private bool _sessionAvailable = true;
    private bool _networkAvailable = true;
    private bool _active;
    private bool _activationRefreshPending;
    private long _activationGeneration;
    private bool _disposed;
    private long _notificationAccessGeneration;
    private long _notificationReadSequence;
    private bool _notificationListConfirmed;
    private string _settingsSection = "Профиль";

    public WorkHubViewModel(IDesktopWorkApiClient client, IEnumerable<string>? capabilities, IFileAccessAdapter? files = null, string? serverAddress = null, bool personal = false, Task.Desktop.Projects.IDesktopProjectsApiClient? searchProjects = null, Task.Desktop.Administration.IDesktopEmployeeDirectory? employeeDirectory = null)
    {
        IsPersonal = personal;
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _files = files ?? new WindowsFileAccessAdapter();
        _capabilities = new(capabilities ?? [], StringComparer.OrdinalIgnoreCase);
        InitializeReminderCommands();
        InitializeSearchFilters(searchProjects, employeeDirectory);
        if (!personal && client is IDesktopObjectLinksClient links)
        {
            var picker = client is IDesktopObjectLinkTargetSearchClient search ? new ObjectLinkTargetPickerViewModel(search, _capabilities) : null;
            Links = new(links, () => CanChangeLinks("ObjectLink.Create"), () => CanChangeLinks("ObjectLink.Delete"),
                () => _active && _sessionAvailable && _networkAvailable && Has("ObjectLink.Read") && CanReadLinkSource,
                picker, corporate: true)
            { ShowTargetId = false };
            Links.Changed += ApplyLinkVersion;
        }
        SelectLinkSourceCommand = new((parameter, _) => { SelectedSearchHit = (DesktopSearchHit)parameter!; return System.Threading.Tasks.Task.CompletedTask; },
            parameter => _active && _sessionAvailable && IsSearch && Has("ObjectLink.Read") && parameter is DesktopSearchHit hit
                && SearchResults.Any(row => row.ObjectId == hit.Source.ObjectId && row.Version == hit.Source.Version && row.ObjectType == hit.ObjectType));
        ServerAddress = serverAddress ?? "Сервер компании";
        RefreshCommand = new(RefreshAsync, parameter => _active && _sessionAvailable && _networkAvailable && CanReadCurrentArea && !_catalogMutationPending && Locations?.IsMutating != true
            && (IsPersonal || !IsSettings || !HasSettingsDraft && !IsSavingSettings)
            && (parameter is not string || IsContacts && ShowContactPeople && HasCompanies && !HasRunningMutation && !IsLoading));
        InitializePagination();
        SearchCommand = new(SearchAsync, _ => _sessionAvailable && _networkAvailable && CanSearch && SearchQuery.Trim().Length is >= 2 and <= 200
            && (_paletteSearchActive || IsPersonal || SearchFilterError is null));
        CreateCatalogItemCommand = new(CreateCatalogItemAsync, _ => CanStartCatalogCreation && !string.IsNullOrWhiteSpace(NewItemName));
        CreateCatalogFolderCommand = new((_, ct) => CreateCatalogEntryAsync("virtual_folder", ct), _ => CanStartCatalogCreation && !string.IsNullOrWhiteSpace(NewItemName));
        DeleteCatalogItemCommand = new(DeleteCatalogItemAsync, p => p is CatalogNodeViewModel node &&
            CanWriteCatalog && Has("FileCatalog.Delete") && _catalogNodes.GetValueOrDefault(node.Id) == node);
        MoveCatalogItemCommand = new(MoveCatalogItemAsync, p => MoveRequest(p) is { } move && CanMoveCatalogItem(move.ItemId, move.ParentId));
        SelectCatalogRootCommand = new((_, _) => { SelectedCatalogItem = null; return System.Threading.Tasks.Task.CompletedTask; }, _ => Has("FileCatalog.Read"));
        AddLocationCommand = new(AddLocationAsync, _ => CanWriteCatalog && CanUpdateLocation && SelectedCatalogItem?.ItemType is "file_reference" or "folder_reference" && !string.IsNullOrWhiteSpace(NewItemPath));
        OpenFileCommand = new(OpenFileAsync, _ => _active && _sessionAvailable && CanOpenFile && SelectedCatalogItem?.ItemType is "file_reference" or "folder_reference");
        DeleteContactCommand = CorporateTrashCommand.Create<DesktopContact>(_client, _closeOperations, "contacts",
            row => (row.Id, row.Version), row => IsCorporate && CanUseServerWrites && IsContacts && ShowContactPeople && !IsLoading &&
                !HasContactCardDraft && Has("Contact.Delete") && Contacts.Contains(row) && row.LifecycleState == "active",
            () => !_disposed && _sessionAvailable && Has("Contact.Restore"),
            row => Contacts = Contacts.Where(p => p.Id != row.Id).ToArray(), () => RefreshCommand.ExecuteAsync(null),
            "Контрагент удалён", text => SetFeedback(text, WorkHubFeedbackKind.Warning), (text, undo) => Deleted?.Invoke(text, undo));
        CreateContactCommand = new(CreateContactAsync, _ => CanUseServerWrites && CanCreateContact && !string.IsNullOrWhiteSpace(NewContactDisplayName));
        MarkReadCommand = new(MarkReadAsync, p => CanUseNotificationWrites && (p as DesktopNotification ?? SelectedNotification) is { Status: not "read" and not "dismissed" });
        MarkAllReadCommand = new(MarkAllReadAsync, _ => CanUseNotificationWrites && Notifications.Any(n => n.Status is not ("read" or "dismissed")));
        OpenNotificationSourceCommand = new(OpenNotificationSourceAsync, p => BackgroundNotificationAccess && p is DesktopNotification { SourceObjectId: not null });
        OpenSearchResultCommand = new(OpenSearchResultAsync, p => p switch
        {
            DesktopSearchHit hit => CanOpenSearchResult(hit.Source),
            DesktopSearchResult result => CanOpenSearchResult(result),
            _ => false,
        });
        RestoreLifecycleItemCommand = new(RestoreLifecycleItemAsync, p => CanUseServerWrites && (p as DesktopLifecycleItem ?? SelectedLifecycleItem) is not null && (IsArchive ? CanRestoreArchive : IsTrash && CanRestoreTrash));
        SaveUserSettingsCommand = new(SaveUserSettingsAsync, _ => CanUseServerWrites && IsSettings && CanUpdateSettings && _userSettings is not null);
        SaveNotificationPreferencesCommand = new(SaveNotificationPreferencesAsync, _ => CanUseServerWrites && IsSettings && CanUpdateSettings && _notificationPreferences is not null);
        SaveOrganizationSettingsCommand = new(SaveOrganizationSettingsAsync, _ => CanUseServerWrites && IsSettings && CanUpdateOrganization && _organizationSettings is not null);
        PropertyChanged += OnSettingsValueChanged;
        if (!IsPersonal)
        {
            SaveUserSettingsCommand.CanExecuteChanged += OnSettingsCommandChanged;
            SaveNotificationPreferencesCommand.CanExecuteChanged += OnSettingsCommandChanged;
            SaveOrganizationSettingsCommand.CanExecuteChanged += OnSettingsCommandChanged;
        }
        InitializeLocations();
        InitializeContactCard();
        InitializeCompanies();
        InitializeInteractions();
        foreach (var command in Commands) command.ExecutionFailed += OnUnexpectedFailure;
        RefreshCommand.CanExecuteChanged += OnRefreshCanExecuteChanged;
    }

    public event Action<string, Guid>? OpenObjectRequested;
    public event Action? NotificationAccessChanged;
    public event Action<DesktopUserSettings>? UserSettingsApplied;
    internal bool BackgroundNotificationAccess => !_disposed && _sessionAvailable && CanReadNotifications;
    internal bool BackgroundSettingsAccess => !_disposed && _sessionAvailable && CanReadSettings;
    private void SetNotificationListConfirmed(bool confirmed)
    {
        if (_notificationListConfirmed == confirmed) return;
        _notificationListConfirmed = confirmed;
        OnPropertyChanged(nameof(ShowNotificationEmpty));
    }

    internal void ClearUnconfirmedNotifications()
    {
        SetNotificationListConfirmed(false);
        Notifications = [];
        SelectedNotification = null;
    }

    internal void ApplyBackgroundNotifications(IReadOnlyList<DesktopNotification> items)
    {
        if (!BackgroundNotificationAccess) { ClearUnconfirmedNotifications(); return; }
        SetNotificationListConfirmed(true);
        var selected = SelectedNotification?.Id;
        Notifications = items;
        SelectedNotification = items.FirstOrDefault(n => n.Id == selected) ?? items.FirstOrDefault();
    }
    public bool IsPersonal { get; }
    public bool IsCorporate => !IsPersonal;
    public string LoadingText => IsPersonal ? "Загружаем личные данные…" : "Проверяем актуальные данные и область доступа…";
    public string LifecycleListTitle => IsTrash ? "Удалённые записи" : "Архивные записи";
    public string LifecycleSearchPlaceholder => IsTrash ? "Найти в корзине…" : "Найти в архиве…";
    public string CatalogPathLabel => IsPersonal ? "Путь к файлу или сетевой папке" : "Локальный путь или разрешённый UNC-путь";
    public string ContactsListName => IsPersonal ? "Личные контрагенты" : "Контрагенты компании";
    private int _firstDayOfWeek = 1;
    public int FirstDayOfWeek { get => _firstDayOfWeek; set => SetProperty(ref _firstDayOfWeek, value); }
    private string _quietStart = "", _quietEnd = "", _quietZone = "";
    public string QuietHoursStart { get => _quietStart; set => SetProperty(ref _quietStart, value); }
    public string QuietHoursEnd { get => _quietEnd; set => SetProperty(ref _quietEnd, value); }
    public string QuietHoursTimeZone { get => _quietZone; set => SetProperty(ref _quietZone, value); }
    public ObjectLinksViewModel? Links { get; }
    public bool HasLinks => Links is not null && Has("ObjectLink.Read") && _sessionAvailable && CanReadCurrentArea && (IsCatalog || IsContacts || IsSearch);
    private DesktopContact? _selectedContact;
    private bool _updatingContacts;
    public DesktopContact? SelectedContact
    {
        get => _selectedContact;
        set
        {
            if (_updatingContacts || !SetProperty(ref _selectedContact, value)) return;
            if (ContactCard is not null) ContactSelectionTask = ContactCard.SelectAsync(value?.Id);
            SetCurrentLinkSource();
        }
    }
    private string _newItemType = "file_reference";
    public IReadOnlyList<CatalogItemTypeChoice> CatalogItemTypes { get; } = [new("file_reference", "Файл"), new("folder_reference", "Папка на диске"), new("virtual_folder", "Виртуальная папка")];
    public string NewItemType { get => _newItemType; set => SetProperty(ref _newItemType, value); }
    public string FileBehaviorText => IsPersonal ? "Приложение хранит только ссылку. Файл открывается на этом компьютере после нажатия «Открыть»." : "Файл не загружается на сервер. Приложение получает разрешённый путь и передаёт Windows после нажатия «Открыть».";
    public string SettingsPersistenceText => IsPersonal ? "Параметры сохраняются только на этом компьютере." : "Личные параметры синхронизируются между устройствами.";
    public string ScopeStatusText => IsPersonal ? "Данные только на этом компьютере" : "Область доступа проверена сервером";
    public IReadOnlyList<DesktopCatalogItem> Catalog { get => _catalog; private set => SetProperty(ref _catalog, value); }
    public IReadOnlyList<DesktopContact> Contacts
    {
        get => _contacts;
        private set
        {
            var selectedId = SelectedContact?.Id;
            // WPF clears SelectedItem synchronously when ItemsSource changes.
            _updatingContacts = true;
            try
            {
                SetProperty(ref _contacts, value.OrderBy(c => c.DisplayName,
                    StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("ru-RU"), true)).ThenBy(c => c.Id).ToArray());
            }
            finally { _updatingContacts = false; }
            SelectedContact = value.FirstOrDefault(contact => contact.Id == selectedId && contact.LifecycleState == "active");
            OnPropertyChanged(nameof(SelectedContact));
        }
    }
    public IReadOnlyList<DesktopSearchResult> SearchResults { get => _searchResults; private set { if (SetProperty(ref _searchResults, value)) NotifySearchPresentation(); } }
    public IReadOnlyList<DesktopNotification> Notifications { get => _notifications; private set { if (SetProperty(ref _notifications, value)) { OnPropertyChanged(nameof(UnreadCount)); OnPropertyChanged(nameof(VisibleNotifications)); OnPropertyChanged(nameof(HasVisibleNotifications)); OnPropertyChanged(nameof(ShowNotificationEmpty)); MarkAllReadCommand.RaiseCanExecuteChanged(); } } }
    public IReadOnlyList<DesktopLifecycleItem> LifecycleItems { get => _lifecycleItems; private set { if (SetProperty(ref _lifecycleItems, value)) NotifyLifecyclePresentation(); } }
    public int UnreadCount => Notifications.Count(n => n.Status is not ("read" or "dismissed"));
    public CatalogNodeViewModel? SelectedCatalogItem
    {
        get => _selectedCatalogItem;
        set
        {
            var previous = _selectedCatalogItem;
            if (!SetProperty(ref _selectedCatalogItem, value)) return;
            if (previous is not null) previous.IsSelected = false;
            if (value is not null) value.IsSelected = true;
            SetCurrentLinkSource();
            Locations?.SetItem(value?.Item);
            NotifyCatalogSelection();
            NotifyCommands();
        }
    }

    public DesktopNotification? SelectedNotification { get => _selectedNotification; set { if (SetProperty(ref _selectedNotification, value)) MarkReadCommand.RaiseCanExecuteChanged(); } }
    public DesktopLifecycleItem? SelectedLifecycleItem
    {
        get => _selectedLifecycleItem;
        set
        {
            if (!SetProperty(ref _selectedLifecycleItem, value)) return;
            NotifyLifecycleStatus();
            RestoreLifecycleItemCommand.RaiseCanExecuteChanged();
        }
    }
    public DesktopSearchHit? SelectedSearchHit { get => _selectedSearchHit; set { SetProperty(ref _selectedSearchHit, value); SetCurrentLinkSource(); } }
    public string SearchQuery { get => _searchQuery; set { if (SetProperty(ref _searchQuery, value)) { OnSearchQueryChanged(); SearchCommand.RaiseCanExecuteChanged(); NotifySearchPresentation(); } } }
    public IReadOnlyList<string> SearchTypeFilters => IsPersonal ? ["Все", "Задачи", "Проекты", "Файлы", "Контрагенты"] : ["Все", "Задачи", "Проекты", "Файлы", "CRM", "Сотрудники"];
    public string SearchTypeFilter { get => _searchTypeFilter; set { if (SetProperty(ref _searchTypeFilter, value)) { NotifySearchPresentation(); if (!IsPersonal && !_paletteSearchActive) ApplySearchFilterControls(); } } }
    public IReadOnlyList<DesktopSearchGroup> SearchGroups => FilteredSearchResults
        .GroupBy(result => SearchGroupLabel(result))
        .OrderBy(group => Array.IndexOf(new[] { "Задачи", "Проекты", "Файлы", IsPersonal ? "Контрагенты" : "CRM", "Сотрудники", "Прочее" }, group.Key))
        .Select(group => new DesktopSearchGroup(group.Key, group.Select(CreateSearchHit).ToArray()))
        .ToArray();
    public IReadOnlyList<DesktopSearchHit> OverlaySearchHits => SearchGroups.SelectMany(group => group.Items).ToArray();
    public int SearchResultCount => FilteredSearchResults.Count;
    public bool HasSearchResults => SearchResultCount > 0;
    public string SearchSummaryText => IsPersonal ? $"{SearchResultCount} результатов в личной базе" : IsOffline
        ? $"{SearchResultCount} доступных результатов из последнего подтверждённого кэша"
        : HasMoreResults ? $"Загружено {SearchResultCount} результатов · доступны следующие страницы"
        : $"{SearchResultCount} доступных результатов · область доступа проверена сервером";
    public IReadOnlyList<string> NotificationFilters { get; } = ["Непрочитанные", "Все"];
    public string NotificationFilter { get => _notificationFilter; set { if (SetProperty(ref _notificationFilter, value)) { OnPropertyChanged(nameof(VisibleNotifications)); OnPropertyChanged(nameof(HasVisibleNotifications)); OnPropertyChanged(nameof(ShowNotificationEmpty)); } } }
    public IReadOnlyList<DesktopNotification> VisibleNotifications => NotificationFilter == "Все" ? Notifications : Notifications.Where(item => item.IsUnread).ToArray();
    public bool ShowNotificationEmpty => _notificationListConfirmed && !HasVisibleNotifications
        && FeedbackKind is not (WorkHubFeedbackKind.Warning or WorkHubFeedbackKind.Error);
    public bool HasVisibleNotifications => VisibleNotifications.Count > 0;
    public IReadOnlyList<string> LifecycleTypeFilters => IsPersonal ? ["Все типы", "Задача", "Проект", "Файл", "Контрагент"] : ["Все типы", "Задача", "Проект", "Событие", "Файл", "Контрагент", "Компания", "Взаимодействие"];
    public string LifecycleQuery { get => _lifecycleQuery; set { if (SetProperty(ref _lifecycleQuery, value)) NotifyLifecyclePresentation(); } }
    public string LifecycleTypeFilter { get => _lifecycleTypeFilter; set { if (SetProperty(ref _lifecycleTypeFilter, value)) NotifyLifecyclePresentation(); } }
    public IReadOnlyList<DesktopLifecycleItem> VisibleLifecycleItems => LifecycleItems
        .Where(item => LifecycleTypeFilter == "Все типы" || item.TypeLabel == LifecycleTypeFilter)
        .Where(item => string.IsNullOrWhiteSpace(LifecycleQuery) || item.Title.Contains(LifecycleQuery.Trim(), StringComparison.CurrentCultureIgnoreCase))
        .ToArray();
    public bool HasVisibleLifecycleItems => VisibleLifecycleItems.Count > 0;
    private bool HasLifecycleFilter => !string.IsNullOrWhiteSpace(LifecycleQuery) || LifecycleTypeFilter != "Все типы";
    private bool LifecycleLoadUnconfirmed => FeedbackKind is WorkHubFeedbackKind.Warning or WorkHubFeedbackKind.Error;

    public string LifecycleEmptyTitle => LifecycleLoadUnconfirmed ? "Записи недоступны"
        : HasLifecycleFilter ? "Совпадений нет" : IsTrash ? "Корзина пуста" : "Архив пуст";
    public string LifecycleEmptyText => LifecycleLoadUnconfirmed ? "Обновите раздел, чтобы проверить список."
        : HasLifecycleFilter ? "Измените поиск или тип объекта. Поиск учитывает загруженные записи."
        : IsTrash ? "Здесь появятся записи, перемещённые в корзину." : "Здесь появятся записи, перемещённые в архив.";

    public string LifecycleStatusTitle => IsArchive ? "Только для чтения"
        : SelectedLifecycleItem?.IsRetentionBlocked == true ? "Юридическое удержание" : "Срок хранения";
    public string? LifecycleStatusText => IsArchive
        ? "История и доступные связи сохраняются."
        : SelectedLifecycleItem is { IsRetentionBlocked: true }
            ? "Автоматическое удаление метаданных приостановлено до снятия удержания."
            : SelectedLifecycleItem?.RetentionText;
    public string LifecycleRestoreText => !(IsArchive ? CanRestoreArchive : CanRestoreTrash)
        ? "У вашей роли нет права на восстановление."
        : !CanUseServerWrites ? "Для восстановления нужны доступ к серверу и действующая сессия."
        : "Сервер проверит доступ и актуальность записи перед восстановлением.";
    public string NewItemName { get => _newItemName; set { if (SetProperty(ref _newItemName, value)) { CreateCatalogItemCommand.RaiseCanExecuteChanged(); CreateCatalogFolderCommand.RaiseCanExecuteChanged(); } } }
    public string NewItemPath { get => _newItemPath; set { if (SetProperty(ref _newItemPath, value)) AddLocationCommand.RaiseCanExecuteChanged(); } }
    public string NewContactFirstName { get => _newContactFirstName; set { if (SetProperty(ref _newContactFirstName, value)) CreateContactCommand.RaiseCanExecuteChanged(); } }
    public string NewContactLastName { get => _newContactLastName; set => SetProperty(ref _newContactLastName, value); }
    public string NewContactDisplayName { get => _newContactDisplayName; set { if (SetProperty(ref _newContactDisplayName, value)) CreateContactCommand.RaiseCanExecuteChanged(); } }
    public string UserLanguage { get => _userLanguage; set => SetProperty(ref _userLanguage, value); }
    public string UserTimeFormat { get => _userTimeFormat; set => SetProperty(ref _userTimeFormat, value); }
    public string UserWorkdayStart { get => _userWorkdayStart; set => SetProperty(ref _userWorkdayStart, value); }
    public string UserWorkdayEnd { get => _userWorkdayEnd; set => SetProperty(ref _userWorkdayEnd, value); }
    public int DefaultTaskDurationMinutes { get => _defaultTaskDurationMinutes; set => SetProperty(ref _defaultTaskDurationMinutes, value); }
    public string DateOnlyReminderTime { get => _dateOnlyReminderTime; set => SetProperty(ref _dateOnlyReminderTime, value); }
    public int DefaultReminderOffsetMinutes { get => _defaultReminderOffsetMinutes; set => SetProperty(ref _defaultReminderOffsetMinutes, value); }
    public bool AutostartEnabled { get => _autostartEnabled; set => SetProperty(ref _autostartEnabled, value); }
    public bool AllowLocalPaths { get => _allowLocalPaths; set => SetProperty(ref _allowLocalPaths, value); }
    public bool ConfirmCatalogDelete { get => _confirmCatalogDelete; set => SetProperty(ref _confirmCatalogDelete, value); }
    public string MissingFileBehavior { get => _missingFileBehavior; set => SetProperty(ref _missingFileBehavior, value); }
    public bool NotificationsEnabled { get => _notificationsEnabled; set => SetProperty(ref _notificationsEnabled, value); }
    public bool DesktopNotificationsEnabled { get => _desktopNotificationsEnabled; set => SetProperty(ref _desktopNotificationsEnabled, value); }
    public bool NotificationSoundEnabled { get => _notificationSoundEnabled; set => SetProperty(ref _notificationSoundEnabled, value); }
    public int DefaultSnoozeMinutes { get => _defaultSnoozeMinutes; set => SetProperty(ref _defaultSnoozeMinutes, value); }
    public int TrashRetentionDays { get => _trashRetentionDays; set => SetProperty(ref _trashRetentionDays, value); }
    public int HistoryRetentionDays { get => _historyRetentionDays; set => SetProperty(ref _historyRetentionDays, value); }
    public int ChangeFeedRetentionDays { get => _changeFeedRetentionDays; set => SetProperty(ref _changeFeedRetentionDays, value); }
    public int RecurrenceHorizonDays { get => _recurrenceHorizonDays; set => SetProperty(ref _recurrenceHorizonDays, value); }
    public IReadOnlyList<string> SettingsSections => IsPersonal ? ["Профиль", "Уведомления"] : ["Профиль", "Уведомления", "Подключение и сервер"];
    public string SettingsSection { get => _settingsSection; set { if (SetProperty(ref _settingsSection, value)) { OnPropertyChanged(nameof(IsProfileSettings)); OnPropertyChanged(nameof(IsNotificationSettings)); OnPropertyChanged(nameof(IsServerSettings)); NotifyCorporateSettingsEditor(); } } }
    public bool IsProfileSettings => SettingsSection == "Профиль";
    public bool IsNotificationSettings => SettingsSection == "Уведомления";
    public bool IsServerSettings => !IsPersonal && SettingsSection == "Подключение и сервер";
    public string ServerAddress { get; }
    public string SettingsConnectionStatus => !_networkAvailable ? "Сервер недоступен · только чтение" : "Подключено · TLS обязателен";
    public string? Message { get => _message; private set => SetProperty(ref _message, value); }
    public WorkHubFeedbackKind FeedbackKind { get => _feedbackKind; private set { if (SetProperty(ref _feedbackKind, value)) { OnPropertyChanged(nameof(HasFeedback)); OnPropertyChanged(nameof(IsFeedbackError)); OnPropertyChanged(nameof(ShowNotificationEmpty)); NotifyLifecycleEmptyState(); } } }
    public bool HasFeedback => !string.IsNullOrWhiteSpace(Message);
    public bool IsFeedbackError => FeedbackKind == WorkHubFeedbackKind.Error;
    public bool IsLoading => _operationDepth > 0;
    public bool IsOffline => !_networkAvailable;
    public bool IsLimitedRole => !CanReadCurrentArea;
    public WorkHubArea Area { get => _area; private set { if (!SetProperty(ref _area, value)) return; OnPropertyChanged(nameof(IsCatalog)); OnPropertyChanged(nameof(IsContacts)); OnPropertyChanged(nameof(IsSearch)); OnPropertyChanged(nameof(IsNotifications)); OnPropertyChanged(nameof(IsArchive)); OnPropertyChanged(nameof(IsTrash)); OnPropertyChanged(nameof(IsLifecycle)); OnPropertyChanged(nameof(IsSettings)); OnPropertyChanged(nameof(AreaTitle)); OnPropertyChanged(nameof(AccessText)); OnPropertyChanged(nameof(IsLimitedRole)); NotifyCommands(); } }
    public bool IsCatalog => Area == WorkHubArea.Catalog;
    public bool IsContacts => Area == WorkHubArea.Contacts;
    public bool IsSearch => Area == WorkHubArea.Search;
    public bool IsNotifications => Area == WorkHubArea.Notifications;
    public bool IsArchive => Area == WorkHubArea.Archive;
    public bool IsTrash => Area == WorkHubArea.Trash;
    public bool IsLifecycle => IsArchive || IsTrash;
    public bool IsSettings => Area == WorkHubArea.Settings;
    public string AreaTitle => Area switch { WorkHubArea.Catalog => "Каталог", WorkHubArea.Contacts => "Контрагенты", WorkHubArea.Search => "Поиск", WorkHubArea.Notifications => "Уведомления", WorkHubArea.Archive => "Архив", WorkHubArea.Trash => "Корзина", WorkHubArea.Settings => "Настройки", _ => "Рабочие данные" };
    public bool CanReadCurrentArea => Area switch { WorkHubArea.Catalog => Has("FileCatalog.Read"), WorkHubArea.Contacts => Has("Contact.Read"), WorkHubArea.Search => CanSearch, WorkHubArea.Notifications => CanReadNotifications || CanManageCorporateReminders, WorkHubArea.Archive => CanReadArchive, WorkHubArea.Trash => CanReadTrash, WorkHubArea.Settings => CanReadSettings || CanReadOrganization, _ => false };
    public bool CanSearch => Has("Search.Use");
    public bool CanCreateCatalog => Has("FileCatalog.Create");
    public bool CanUpdateLocation => Has("FileLocation.Update");
    public bool CanOpenFile => Has("FileReference.Open");
    public bool CanCreateContact => Has("Contact.Create");
    public bool CanReadNotifications => Has("Notification.ReadOwn");
    public bool CanReadArchive => Has("History.Read");
    public bool CanRestoreArchive => Has("Archive.Restore");
    public bool CanReadTrash => Has("Trash.Read");
    public bool CanRestoreTrash => Has("Trash.Restore");
    public bool CanReadSettings => Has("Settings.ReadOwn");
    public bool CanUpdateSettings => Has("Settings.UpdateOwn");
    public bool CanReadOrganization => Has("Organization.Read");
    public bool CanUpdateOrganization => Has("Organization.Update");
    public string AccessText => IsPersonal ? "Личное пространство · Данные на этом компьютере · Файлы хранятся на диске" : !_networkAvailable ? "Offline · подтверждённые данные только для просмотра"
        : CanReadCurrentArea ? IsArchive ? "Доступная история объектов · только чтение" : IsTrash ? "Сроки хранения по политике компании · файлы сохраняются" : IsSettings ? "Настройки синхронизируются с сервером компании" : "Данные сервера компании · доступ по текущим правам" : "Ограниченная роль · раздел не входит в текущую область доступа";
    public string LastSuccessfulRefreshText => _lastRefresh is null ? "Раздел ещё не обновлялся" : $"Обновлено {_lastRefresh.Value.ToLocalTime():HH:mm}";
    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand SearchCommand { get; }
    public AsyncCommand CreateCatalogItemCommand { get; }
    public AsyncCommand AddLocationCommand { get; }
    public AsyncCommand OpenFileCommand { get; }
    public string? ContactDeleteConfirmation => Has("Contact.Restore") ? null : "У вас нет прав на восстановление контрагента. Удалить контрагента?";
    public AsyncCommand DeleteContactCommand { get; }
    public AsyncCommand CreateContactCommand { get; }
    public AsyncCommand MarkReadCommand { get; }
    public AsyncCommand MarkAllReadCommand { get; }
    public AsyncCommand OpenNotificationSourceCommand { get; }
    public AsyncCommand OpenSearchResultCommand { get; }
    public AsyncCommand RestoreLifecycleItemCommand { get; }
    public AsyncCommand SaveUserSettingsCommand { get; }
    public AsyncCommand SaveNotificationPreferencesCommand { get; }
    public AsyncCommand SaveOrganizationSettingsCommand { get; }
    private IEnumerable<AsyncCommand> Commands => [SelectLinkSourceCommand, RefreshCommand, LoadMoreCommand, SearchCommand, CreateCatalogItemCommand, CreateCatalogFolderCommand, MoveCatalogItemCommand, DeleteCatalogItemCommand, SelectCatalogRootCommand, AddLocationCommand, OpenFileCommand, DeleteContactCommand, CreateContactCommand, MarkReadCommand, MarkAllReadCommand, OpenNotificationSourceCommand, OpenSearchResultCommand, RestoreLifecycleItemCommand, SaveUserSettingsCommand, SaveNotificationPreferencesCommand, SaveOrganizationSettingsCommand, .. _reminderCommands];

    internal bool HasRunningMutation => new[] { CreateCatalogItemCommand, CreateCatalogFolderCommand, MoveCatalogItemCommand, DeleteCatalogItemCommand, AddLocationCommand, DeleteContactCommand, CreateContactCommand,
        RestoreLifecycleItemCommand, SaveUserSettingsCommand, SaveNotificationPreferencesCommand, SaveOrganizationSettingsCommand,
        SaveReminderCommand, CancelReminderCommand, RestoreReminderCommand, SnoozeReminderCommand, DismissReminderCommand, SnoozeNotificationCommand }
        .Any(command => command.IsExecuting) || ContactInteractions?.IsMutating == true || CompanyInteractions?.IsMutating == true || Companies?.IsBusy == true || ContactCard?.IsSaving == true || _catalogMutationPending || Locations?.IsMutating == true || Links?.IsMutating == true;
    internal bool HasProfileDraft => _userSettings is not null && _userSettings != (_userSettings with
    {
        Language = UserLanguage,
        FirstDayOfWeek = FirstDayOfWeek,
        TimeFormat = UserTimeFormat,
        WorkdayStart = UserWorkdayStart,
        WorkdayEnd = UserWorkdayEnd,
        DefaultTaskDurationMinutes = DefaultTaskDurationMinutes,
        DefaultReminderOffsetMinutes = DefaultReminderOffsetMinutes,
        DateOnlyReminderTime = DateOnlyReminderTime,
        AutostartEnabled = AutostartEnabled,
        AllowLocalPaths = AllowLocalPaths,
        ConfirmCatalogDelete = ConfirmCatalogDelete,
        MissingFileBehavior = MissingFileBehavior,
    });
    internal bool HasNotificationDraft => _notificationPreferences is not null && _notificationPreferences != (_notificationPreferences with
    {
        Enabled = NotificationsEnabled,
        DesktopEnabled = DesktopNotificationsEnabled,
        SoundEnabled = NotificationSoundEnabled,
        DefaultSnoozeMinutes = DefaultSnoozeMinutes,
        QuietHoursStart = string.IsNullOrWhiteSpace(QuietHoursStart) ? null : QuietHoursStart,
        QuietHoursEnd = string.IsNullOrWhiteSpace(QuietHoursEnd) ? null : QuietHoursEnd,
        QuietHoursTimeZone = string.IsNullOrWhiteSpace(QuietHoursTimeZone) ? null : QuietHoursTimeZone,
    });
    internal bool HasOrganizationDraft => _organizationSettings is not null && _organizationSettings != (_organizationSettings with
    {
        TrashRetentionDays = TrashRetentionDays,
        HistoryRetentionDays = HistoryRetentionDays,
        ChangeFeedRetentionDays = ChangeFeedRetentionDays,
        RecurrenceHorizonDays = RecurrenceHorizonDays,
    });

    public void Activate(WorkHubArea area)
    {
        _activationRefreshPending = false;
        _activation?.Cancel(); _activation?.Dispose(); _activation = new();
        Interlocked.Increment(ref _activationGeneration);
        ResetListPagination();
        if (area != Area && IsLifecycle) LifecycleItems = [];
        Area = area; _active = true;
        OnPropertyChanged(nameof(LifecycleListTitle));
        OnPropertyChanged(nameof(LifecycleSearchPlaceholder));
        NotifyLifecycleStatus();
        NotifyLifecycleEmptyState();
        UpdateLinkAccess(); SetCurrentLinkSource();
        SetFeedback(null, WorkHubFeedbackKind.None);
        _activationRefreshPending = true;
        NotifyCommands();
        TryStartActivationRefresh();
    }

    public void Deactivate() { _active = false; Links?.SetSource(Guid.Empty, 0); UpdateLinkAccess(); _activationRefreshPending = false; Interlocked.Increment(ref _activationGeneration); _activation?.Cancel(); NotifyCommands(); }
    public void UpdateCapabilities(IEnumerable<string>? capabilities)
    {
        ++_notificationAccessGeneration;
        ++_searchObjectGeneration;
        ResetListPagination();
        InvalidateSearch();
        _capabilities.Clear();
        foreach (var capability in capabilities ?? []) _capabilities.Add(capability);
        if (IsLifecycle && !CanReadCurrentArea) LifecycleItems = [];
        if (Has("Contact.Read")) ContactCard?.InvalidateScope();
        else InvalidateContactScope();
        Companies?.InvalidateScope();
        ResetSearchFilterAccess();
        Locations?.SetItem(null);
        Locations?.SetItem(SelectedCatalogItem?.Item);
        UpdateLinkAccess(); SetCurrentLinkSource();
        if (!CanReadNotifications) ClearUnconfirmedNotifications();
        if (!CanManageCorporateReminders) ClearCorporateReminders();
        OnPropertyChanged(nameof(CanManageCorporateReminders));
        NotificationAccessChanged?.Invoke();
        NotifyCommands();
    }
    public void UpdateSessionState(bool available) { ++_notificationAccessGeneration; _sessionAvailable = available; ResetSearchFilterAccess(); if (!available) { Companies?.InvalidateScope(); InvalidateContactScope(); ResetListPagination(); LifecycleItems = []; ClearUnconfirmedNotifications(); ClearCorporateReminders(); InvalidateSearch(); Links?.SetSource(Guid.Empty, 0); SetFeedback("Сессия завершена. Выполните вход снова.", WorkHubFeedbackKind.Error); _activation?.Cancel(); } UpdateLinkAccess(); SetCurrentLinkSource(); NotificationAccessChanged?.Invoke(); NotifyCommands(); }
    public void UpdateConnectivity(bool available)
    {
        if (_networkAvailable == available) return;
        _networkAvailable = available;
        UpdateLinkAccess();
        UpdateSearchFilterConnectivity();
        if (!available)
        {
            ++_searchGeneration;
            _searchDebounce?.Cancel();
            _searchRequest?.Cancel();
            SearchCommand.Cancel();
            IsSearchLoading = false;
        }
        if (!available) SetFeedback("Сервер недоступен. Показаны только последние подтверждённые данные; действия записи отключены.", WorkHubFeedbackKind.Warning);
        else if (FeedbackKind == WorkHubFeedbackKind.Warning) SetFeedback("Подключение восстановлено. Обновите раздел, чтобы получить актуальные данные.", WorkHubFeedbackKind.Info);
        OnPropertyChanged(nameof(IsOffline));
        OnPropertyChanged(nameof(SettingsConnectionStatus));
        OnPropertyChanged(nameof(AccessText));
        OnPropertyChanged(nameof(SearchSummaryText));
        OnPropertyChanged(nameof(IsLimitedRole));
        NotifyCommands();
    }

    public async System.Threading.Tasks.Task EnsureNotificationsAsync(CancellationToken cancellationToken = default)
    {
        SetNotificationListConfirmed(false);
        if (!_sessionAvailable || !_networkAvailable || !CanReadNotifications)
        {
            if (_sessionAvailable && _networkAvailable && CanManageCorporateReminders) { await RefreshRemindersAsync(cancellationToken); return; }
            if (!CanReadNotifications) SetFeedback("Ограниченная роль: уведомления недоступны.", WorkHubFeedbackKind.Warning);
            return;
        }

        BeginOperation();
        try
        {
            var generation = _notificationAccessGeneration;
            var sequence = ++_notificationReadSequence;
            var result = await _client.GetNotificationsAsync(cancellationToken);
            if (!BackgroundNotificationAccess || generation != _notificationAccessGeneration
                || sequence != _notificationReadSequence || cancellationToken.IsCancellationRequested) return;
            if (result is DesktopWorkResult<IReadOnlyList<DesktopNotification>>.Forbidden)
                ClearUnconfirmedNotifications();
            SetNotificationListConfirmed(result is DesktopWorkResult<IReadOnlyList<DesktopNotification>>.Succeeded);
            Apply(result, value =>
            {
                Notifications = value;
                SelectedNotification = value.FirstOrDefault();
            });
            if (result is DesktopWorkResult<IReadOnlyList<DesktopNotification>>.Succeeded) await RefreshRemindersAsync(cancellationToken);
        }
        finally { EndOperation(); }
    }

    private async System.Threading.Tasks.Task RefreshAsync(object? parameter, CancellationToken ct)
    {
        SetFeedback(null, WorkHubFeedbackKind.None);
        BeginOperation();
        try
        {
            switch (Area)
            {
                case WorkHubArea.Catalog:
                    var previousLocationLoad = Locations?.SelectionLoad;
                    if (await ReloadCatalogAsync(ct) && Locations is { IsVisible: true } locations)
                    {
                        if (ReferenceEquals(previousLocationLoad, locations.SelectionLoad)) await locations.RefreshCommand.ExecuteAsync(null, ct);
                        else await locations.SelectionLoad;
                    }
                    break;
                case WorkHubArea.Contacts when ShowCompanies: if (Companies is not null) await Companies.LoadListAsync(ct: ct); break;
                case WorkHubArea.Contacts:
                    var query = (parameter as string)?.Trim();
                    if (query is not null && query != ContactResultsQuery && HasContactCardDraft)
                    {
                        SetFeedback("Сохраните или отмените изменения в карточке перед поиском.", WorkHubFeedbackKind.Warning);
                        break;
                    }
                    if (query is not null) ContactQuery = query;
                    await LoadListPageAsync(false, ct, query);
                    break;
                case WorkHubArea.Notifications: await EnsureNotificationsAsync(ct); break;
                case WorkHubArea.Search when SearchQuery.Trim().Length >= 2: await SearchCoreAsync(ct); break;
                case WorkHubArea.Search: SearchResults = []; SetFeedback("Введите запрос длиной не менее двух символов.", WorkHubFeedbackKind.Info); break;
                case WorkHubArea.Archive: await LoadListPageAsync(false, ct); break;
                case WorkHubArea.Trash: await LoadListPageAsync(false, ct); break;
                case WorkHubArea.Settings: await RefreshSettingsAsync(ct); break;
            }
        }
        finally { EndOperation(); NotifyCommands(); }
    }

    private async System.Threading.Tasks.Task RefreshSettingsAsync(CancellationToken ct)
    {
        if (CanReadSettings)
        {
            Apply(await _client.GetUserSettingsAsync(ct), LoadUserSettings);
            Apply(await _client.GetNotificationPreferencesAsync(ct), LoadNotificationPreferences);
        }
        if (CanReadOrganization) Apply(await _client.GetOrganizationSettingsAsync(ct), LoadOrganizationSettings);
    }

    private async System.Threading.Tasks.Task SearchAsync(object? _, CancellationToken ct)
    {
        // An explicit search replaces any queued automatic search. Otherwise its delayed
        // first page can cancel pagination that started after this request completed.
        var debounce = _searchDebounce;
        _searchDebounce = null;
        debounce?.Cancel();
        SetFeedback(null, WorkHubFeedbackKind.None);
        await SearchCoreAsync(ct);
    }

    private System.Threading.Tasks.Task CreateCatalogItemAsync(object? _, CancellationToken ct) => CreateCatalogEntryAsync(NewItemType, ct);
    private async System.Threading.Tasks.Task AddLocationAsync(object? _, CancellationToken ct)
    {
        var item = SelectedCatalogItem; if (item is null) return;
        _catalogMutationPending = true;
        BeginOperation();
        NotifyCommands();
        try
        {
            var result = await _closeOperations.TrackAsync(() => _client.AddLocationAsync(item.Id, item.Version, NewItemPath, ct));
            if (result is DesktopWorkResult<bool>.Succeeded)
            {
                _catalogSnapshotCurrent = false;
                NewItemPath = string.Empty;
                if (await ReloadCatalogAsync(ct, item.Id)) SetFeedback("Расположение файла сохранено.", WorkHubFeedbackKind.Success);
            }
            else await RecoverCatalogErrorAsync(result, ct);
        }
        catch { _catalogSnapshotCurrent = false; throw; }
        finally { _catalogMutationPending = false; EndOperation(); NotifyCommands(); }
    }
    private async System.Threading.Tasks.Task OpenFileAsync(object? _, CancellationToken ct)
    {
        var item = SelectedCatalogItem; if (item is null) return;
        Apply(await _client.ResolveLocationAsync(item.Id, ct), location =>
        {
            if (location is null || !location.CanOpenOnDevice || location.RawPath is null) { SetFeedback("На этом компьютере нет доступного расположения файла.", WorkHubFeedbackKind.Warning); return; }
            SetFeedback(_files.Open(location.RawPath).Message, WorkHubFeedbackKind.Info);
        });
    }
    private async System.Threading.Tasks.Task CreateContactAsync(object? _, CancellationToken ct)
    {
        var name = NewContactDisplayName.Trim();
        var first = string.IsNullOrWhiteSpace(NewContactFirstName) ? Task.Application.ProductData.CounterpartyProfile.ShortName(name) : NewContactFirstName;
        DesktopContact draft;
        try { draft = new(Guid.Empty, 0, name, first, NewContactLastName, null, "active", "active") { Profile = NewProfile.Build() }; }
        catch (ArgumentException error) { SetFeedback(error.Message, WorkHubFeedbackKind.Warning); return; }
        Apply(await _closeOperations.TrackAsync(() => _client is IPartyClient parties
            ? parties.CreatePartyAsync(draft, ct)
            : _client.CreateContactAsync(first, NewContactLastName, name, ct)), value =>
        {
            if (ContactResultsQuery.Length == 0)
            {
                Contacts = [value, .. Contacts];
                if (!HasContactCardDraft) SelectedContact = value;
            }
            NewProfile = new();
            OnPropertyChanged(nameof(NewProfile));
            NewContactFirstName = NewContactLastName = NewContactDisplayName = string.Empty;
            SetFeedback("Контрагент создан и доступен для связей с работой.", WorkHubFeedbackKind.Success);
        });
    }
    private async System.Threading.Tasks.Task MarkReadAsync(object? parameter, CancellationToken ct)
    {
        var item = parameter as DesktopNotification ?? SelectedNotification; if (item is null) return;
        Apply(await _client.MarkNotificationReadAsync(item.Id, ct), _ => { Notifications = Notifications.Select(n => n.Id == item.Id ? n with { Status = "read" } : n).ToArray(); SelectedNotification = Notifications.First(n => n.Id == item.Id); SetFeedback("Уведомление отмечено прочитанным.", WorkHubFeedbackKind.Success); });
    }
    private async System.Threading.Tasks.Task MarkAllReadAsync(object? _, CancellationToken ct)
    {
        var ids = Notifications.Where(n => n.Status is not ("read" or "dismissed")).Take(500).Select(n => n.Id).ToArray();
        Apply(await _client.MarkAllNotificationsReadAsync(ids, ct), _ => { var selected = ids.ToHashSet(); Notifications = Notifications.Select(n => selected.Contains(n.Id) ? n with { Status = "read" } : n).ToArray(); SetFeedback(ids.Length == 500 && UnreadCount > 0 ? "Отмечены первые 500 уведомлений. Повторите для оставшихся." : "Все уведомления отмечены прочитанными.", WorkHubFeedbackKind.Success); });
    }
    private async System.Threading.Tasks.Task RestoreLifecycleItemAsync(object? parameter, CancellationToken ct)
    {
        var item = parameter as DesktopLifecycleItem ?? SelectedLifecycleItem; if (item is null) return;
        var activation = _activationGeneration;
        var result = IsArchive
            ? await _closeOperations.TrackAsync(() => _client.RestoreArchiveAsync(item.ObjectId, item.Version, ct))
            : await _closeOperations.TrackAsync(() => _client.RestoreTrashAsync(item.ObjectId, item.Version, ct));
        if (activation != _activationGeneration || !_sessionAvailable || !CanReadCurrentArea) return;
        Apply(result, _ =>
        {
            LifecycleItems = LifecycleItems.Where(candidate => candidate.ObjectId != item.ObjectId).ToArray();
            SelectFirstVisibleLifecycleItem();
            SetFeedback(IsArchive ? "Объект возвращён из архива." : "Объект восстановлен из корзины.", WorkHubFeedbackKind.Success);
        });
    }
    private async System.Threading.Tasks.Task SaveUserSettingsAsync(object? parameter, CancellationToken ct)
    {
        if (_userSettings is null) return;
        if (ProfileSettingsError is { } error) { SetFeedback(error, WorkHubFeedbackKind.Warning); return; }
        if (UserLanguage.Trim().Length is < 2 or > 16 || UserTimeFormat is not ("12h" or "24h") ||
            !TimeOnly.TryParse(UserWorkdayStart, out _) || !TimeOnly.TryParse(UserWorkdayEnd, out _) ||
            DefaultTaskDurationMinutes is < 5 or > 1440 || DefaultReminderOffsetMinutes is < 0 or > 525600 ||
            MissingFileBehavior is not ("show_actions" or "keep_inactive" or "prompt_relink"))
        { SetFeedback("Проверьте формат времени и допустимые значения настроек.", WorkHubFeedbackKind.Warning); return; }
        var draft = _userSettings with { Language = UserLanguage.Trim(), FirstDayOfWeek = FirstDayOfWeek, TimeFormat = UserTimeFormat, WorkdayStart = NormalizeTime(UserWorkdayStart), WorkdayEnd = NormalizeTime(UserWorkdayEnd), DefaultTaskDurationMinutes = DefaultTaskDurationMinutes, DefaultReminderOffsetMinutes = DefaultReminderOffsetMinutes, DateOnlyReminderTime = NormalizeTime(DateOnlyReminderTime), AutostartEnabled = AutostartEnabled, AllowLocalPaths = AllowLocalPaths, ConfirmCatalogDelete = ConfirmCatalogDelete, MissingFileBehavior = MissingFileBehavior };
        Apply(await _closeOperations.TrackAsync(() => _client.UpdateUserSettingsAsync(draft, ct)), value => { LoadUserSettings(value); SetFeedback(IsPersonal ? "Настройки сохранены на этом компьютере." : "Личные настройки сохранены на сервере.", WorkHubFeedbackKind.Success); });
    }
    private async System.Threading.Tasks.Task SaveNotificationPreferencesAsync(object? _, CancellationToken ct)
    {
        if (_notificationPreferences is null) return;
        if (NotificationSettingsError is { } error) { SetFeedback(error, WorkHubFeedbackKind.Warning); return; }
        if (DefaultSnoozeMinutes is < 1 or > 10080) { SetFeedback("Отсрочка должна быть от 1 до 10080 минут.", WorkHubFeedbackKind.Warning); return; }
        var draft = _notificationPreferences with { Enabled = NotificationsEnabled, DesktopEnabled = DesktopNotificationsEnabled, SoundEnabled = NotificationSoundEnabled, DefaultSnoozeMinutes = DefaultSnoozeMinutes, QuietHoursStart = string.IsNullOrWhiteSpace(QuietHoursStart) ? null : NormalizeTime(QuietHoursStart), QuietHoursEnd = string.IsNullOrWhiteSpace(QuietHoursEnd) ? null : NormalizeTime(QuietHoursEnd), QuietHoursTimeZone = string.IsNullOrWhiteSpace(QuietHoursTimeZone) ? null : QuietHoursTimeZone };
        Apply(await _closeOperations.TrackAsync(() => _client.UpdateNotificationPreferencesAsync(draft, ct)), value => { LoadNotificationPreferences(value); SetFeedback("Настройки уведомлений сохранены.", WorkHubFeedbackKind.Success); });
    }
    private async System.Threading.Tasks.Task SaveOrganizationSettingsAsync(object? _, CancellationToken ct)
    {
        if (_organizationSettings is null) return;
        if (TrashRetentionDays < 1 || HistoryRetentionDays < 1 || ChangeFeedRetentionDays < 1 || RecurrenceHorizonDays < 1)
        { SetFeedback("Сроки хранения и горизонт повторений должны быть положительными.", WorkHubFeedbackKind.Warning); return; }
        var draft = _organizationSettings with { TrashRetentionDays = TrashRetentionDays, HistoryRetentionDays = HistoryRetentionDays, ChangeFeedRetentionDays = ChangeFeedRetentionDays, RecurrenceHorizonDays = RecurrenceHorizonDays };
        Apply(await _closeOperations.TrackAsync(() => _client.UpdateOrganizationSettingsAsync(draft, ct)), value => { LoadOrganizationSettings(value); SetFeedback("Настройки организации сохранены.", WorkHubFeedbackKind.Success); });
    }
    private System.Threading.Tasks.Task OpenSearchResultAsync(object? parameter, CancellationToken _)
    {
        var result = parameter switch
        {
            DesktopSearchHit hit => hit.Source,
            DesktopSearchResult source => source,
            _ => null,
        };
        if (result is not null && CanOpenSearchResult(result))
        {
            if (result.ObjectType == "file_location" && result.ParentObjectId is null)
                SetFeedback("Не удалось определить файл для выбранного расположения. Обновите поиск.", WorkHubFeedbackKind.Warning);
            else OpenObjectRequested?.Invoke(result.ObjectType,
                result.ObjectType == "file_location" ? result.ParentObjectId!.Value : result.ObjectId);
        }
        return System.Threading.Tasks.Task.CompletedTask;
    }
    private async System.Threading.Tasks.Task OpenNotificationSourceAsync(object? parameter, CancellationToken ct)
    {
        if (!BackgroundNotificationAccess || parameter is not DesktopNotification notification) return;
        var generation = _notificationAccessGeneration;
        if (_client is DesktopWorkApiClient api)
        {
            var result = await api.GetNotificationAsync(notification.Id, ct);
            if (!BackgroundNotificationAccess || generation != _notificationAccessGeneration || ct.IsCancellationRequested) return;
            if (result is not DesktopWorkResult<DesktopNotification>.Succeeded ok)
            { Apply(result, _ => { }); return; }
            notification = ok.Value;
        }
        if (notification.SourceObjectId is { } id)
        {
            var type = notification.SourceObjectType ?? (notification.NotificationType.Split(['.', '_'], 2)[0] switch
            {
                "file" or "catalog" => "catalog_item",
                "calendar" => "calendar_event",
                var value => value,
            });
            OpenObjectRequested?.Invoke(type, id);
        }
    }

    private void LoadUserSettings(DesktopUserSettings value)
    {
        RestoreUserSettingsFields(value);
        SaveUserSettingsCommand.RaiseCanExecuteChanged();
        UserSettingsApplied?.Invoke(value);
    }

    private void RestoreUserSettingsFields(DesktopUserSettings value)
    {
        _userSettings = value; UserLanguage = value.Language; UserTimeFormat = value.TimeFormat;
        FirstDayOfWeek = value.FirstDayOfWeek;
        UserWorkdayStart = value.WorkdayStart; UserWorkdayEnd = value.WorkdayEnd;
        DateOnlyReminderTime = value.DateOnlyReminderTime;
        DefaultTaskDurationMinutes = value.DefaultTaskDurationMinutes; DefaultReminderOffsetMinutes = value.DefaultReminderOffsetMinutes;
        AutostartEnabled = value.AutostartEnabled; AllowLocalPaths = value.AllowLocalPaths;
        ConfirmCatalogDelete = value.ConfirmCatalogDelete; MissingFileBehavior = value.MissingFileBehavior;
        NotifyCorporateSettingsEditor();
    }

    private void LoadNotificationPreferences(DesktopNotificationPreferences value)
    {
        _notificationPreferences = value; NotificationsEnabled = value.Enabled; DesktopNotificationsEnabled = value.DesktopEnabled;
        QuietHoursStart = value.QuietHoursStart ?? ""; QuietHoursEnd = value.QuietHoursEnd ?? ""; QuietHoursTimeZone = value.QuietHoursTimeZone ?? "";
        NotificationSoundEnabled = value.SoundEnabled; DefaultSnoozeMinutes = value.DefaultSnoozeMinutes;
        SaveNotificationPreferencesCommand.RaiseCanExecuteChanged();
    }
    private void LoadOrganizationSettings(DesktopOrganizationSettings value)
    {
        _organizationSettings = value; TrashRetentionDays = value.TrashRetentionDays; HistoryRetentionDays = value.HistoryRetentionDays;
        ChangeFeedRetentionDays = value.ChangeFeedRetentionDays; RecurrenceHorizonDays = value.RecurrenceHorizonDays;
        SaveOrganizationSettingsCommand.RaiseCanExecuteChanged();
    }

    private void Apply<T>(DesktopWorkResult<T> result, Action<T> success)
    {
        switch (result)
        {
            case DesktopWorkResult<T>.Succeeded ok:
                SetFeedback(null, WorkHubFeedbackKind.None);
                success(ok.Value);
                _lastRefresh = DateTimeOffset.UtcNow;
                OnPropertyChanged(nameof(LastSuccessfulRefreshText));
                break;
            case DesktopWorkResult<T>.Forbidden: SetFeedback("Недостаточно прав или доступ к объекту изменился. Защищённые данные не показаны.", WorkHubFeedbackKind.Warning); break;
            case DesktopWorkResult<T>.AuthenticationFailure: SetFeedback("Сессия завершена. Выполните вход снова.", WorkHubFeedbackKind.Error); break;
            case DesktopWorkResult<T>.ValidationFailure invalid: SetFeedback(invalid.Message, WorkHubFeedbackKind.Warning); break;
            case DesktopWorkResult<T>.NotFound: SetFeedback("Объект больше не доступен. Состояние цели могло измениться; действие не выполнено.", WorkHubFeedbackKind.Warning); break;
            case DesktopWorkResult<T>.Conflict: SetFeedback("Данные изменились. Обновите раздел и повторите действие.", WorkHubFeedbackKind.Warning); break;
            case DesktopWorkResult<T>.ServerUnavailable:
                UpdateConnectivity(false);
                SetFeedback("Сервер временно недоступен. Подтверждённые данные сохранены без изменений.", WorkHubFeedbackKind.Error);
                break;
            default: SetFeedback("Сервер вернул неподтверждённые данные. Они не отображены.", WorkHubFeedbackKind.Error); break;
        }
    }

    private IReadOnlyList<DesktopSearchResult> FilteredSearchResults => SearchResults
        .Where(result => _paletteSearchActive || !IsPersonal || SearchTypeFilter == "Все" || SearchGroupLabel(result) == SearchTypeFilter)
        .ToArray();
    private string SearchGroupLabel(DesktopSearchResult result) => IsPersonal && result.GroupLabel == "CRM" ? "Контрагенты" : result.GroupLabel;

    private DesktopSearchHit CreateSearchHit(DesktopSearchResult result)
    {
        var query = SearchQuery.Trim();
        if (query.Length == 0) return new(result, result.Title, string.Empty, string.Empty);
        var index = result.Title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        return index < 0
            ? new(result, result.Title, string.Empty, string.Empty)
            : new(result, result.Title[..index], result.Title.Substring(index, query.Length), result.Title[(index + query.Length)..]);
    }

    private void NotifySearchPresentation()
    {
        OnPropertyChanged(nameof(SearchGroups));
        OnPropertyChanged(nameof(OverlaySearchHits));
        OnPropertyChanged(nameof(SearchResultCount));
        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(SearchSummaryText));
        OnPropertyChanged(nameof(SearchPageNotice));
        SelectedSearchHit = SearchGroups.SelectMany(group => group.Items).FirstOrDefault();
    }

    private void NotifyLifecyclePresentation()
    {
        OnPropertyChanged(nameof(VisibleLifecycleItems));
        OnPropertyChanged(nameof(HasVisibleLifecycleItems));
        NotifyLifecycleEmptyState();
        SelectFirstVisibleLifecycleItem();
    }

    private void NotifyLifecycleEmptyState()
    {
        OnPropertyChanged(nameof(LifecycleEmptyTitle));
        OnPropertyChanged(nameof(LifecycleEmptyText));
    }

    private void NotifyLifecycleStatus()
    {
        OnPropertyChanged(nameof(LifecycleStatusTitle));
        OnPropertyChanged(nameof(LifecycleStatusText));
    }

    private void SelectFirstVisibleLifecycleItem()
    {
        var visible = VisibleLifecycleItems;
        if (SelectedLifecycleItem is null || !visible.Contains(SelectedLifecycleItem))
            SelectedLifecycleItem = visible.FirstOrDefault();
    }

    private void BeginOperation()
    {
        _operationDepth++;
        if (_operationDepth == 1)
        {
            OnPropertyChanged(nameof(IsLoading));
            if (IsCatalog) NotifyCatalogAccess();
        }
    }

    private void EndOperation()
    {
        _operationDepth = Math.Max(0, _operationDepth - 1);
        if (_operationDepth == 0)
        {
            OnPropertyChanged(nameof(IsLoading));
            if (IsContacts) RefreshCommand.RaiseCanExecuteChanged();
        }
        NotifyPagination();
    }

    private void SetFeedback(string? message, WorkHubFeedbackKind kind)
    {
        Message = message;
        FeedbackKind = string.IsNullOrWhiteSpace(message) ? WorkHubFeedbackKind.None : kind;
        OnPropertyChanged(nameof(HasFeedback));
    }

    private bool Has(string capability) => _capabilities.Contains(capability);
    private bool CanUseServerWrites => _active && _sessionAvailable && _networkAvailable;
    private bool CanUseNotificationWrites => _sessionAvailable && _networkAvailable && CanReadNotifications;
    private void OnRefreshCanExecuteChanged(object? sender, EventArgs e)
    {
        NotifyPagination();
        TryStartActivationRefresh();
    }
    private void TryStartActivationRefresh()
    {
        if (_disposed || !_activationRefreshPending || !_active || _activation is null || !RefreshCommand.CanExecute(null)) return;
        var generation = Volatile.Read(ref _activationGeneration);
        var cancellationToken = _activation.Token;
        _activationRefreshPending = false;
        _ = ExecuteActivationRefreshAsync(generation, cancellationToken);
    }
    private async System.Threading.Tasks.Task ExecuteActivationRefreshAsync(long generation, CancellationToken cancellationToken)
    {
        var started = await RefreshCommand.ExecuteAsync(null, cancellationToken);
        if (!started && !_disposed && _active && generation == Volatile.Read(ref _activationGeneration))
        {
            _activationRefreshPending = true;
            TryStartActivationRefresh();
        }
    }
    private void NotifyCommands() { ContactInteractions?.UpdateAccess(); CompanyInteractions?.UpdateAccess(); Companies?.UpdateAccess(); ShowCompaniesCommand?.RaiseCanExecuteChanged(); ShowContactsCommand?.RaiseCanExecuteChanged(); ContactCard?.UpdateAccess(); OnPropertyChanged(nameof(CanAddCatalogPaths)); NotifyCatalogAccess(); OnPropertyChanged(nameof(CanCreateContact)); Locations?.UpdateAccess(); OnPropertyChanged(nameof(HasLinks)); OnPropertyChanged(nameof(CanReadCurrentArea)); OnPropertyChanged(nameof(CanReadArchive)); OnPropertyChanged(nameof(CanRestoreArchive)); OnPropertyChanged(nameof(CanReadTrash)); OnPropertyChanged(nameof(CanRestoreTrash)); OnPropertyChanged(nameof(LifecycleRestoreText)); OnPropertyChanged(nameof(CanReadSettings)); OnPropertyChanged(nameof(CanUpdateSettings)); OnPropertyChanged(nameof(CanReadOrganization)); OnPropertyChanged(nameof(CanUpdateOrganization)); OnPropertyChanged(nameof(AccessText)); OnPropertyChanged(nameof(IsLimitedRole)); OnPropertyChanged(nameof(CanUseSearchPage)); OnPropertyChanged(nameof(SearchPageNotice)); foreach (var command in Commands) command.RaiseCanExecuteChanged(); }
    private void OnUnexpectedFailure(Exception _) => SetFeedback("Не удалось завершить действие. Подтверждённые данные не изменены.", WorkHubFeedbackKind.Error);
    public void Dispose() { if (_disposed) return; _disposed = true; DisposeSearchFilters(); InvalidateSearch(); EndPaletteSearch(); ContactInteractions?.Dispose(); CompanyInteractions?.Dispose(); Companies?.Dispose(); ShowCompaniesCommand.Dispose(); ShowContactsCommand.Dispose(); ContactCard?.Dispose(); Locations?.Dispose(); Links?.Dispose(); _activationRefreshPending = false; RefreshCommand.CanExecuteChanged -= OnRefreshCanExecuteChanged; _activation?.Cancel(); _activation?.Dispose(); foreach (var command in Commands) command.Dispose(); }
}
