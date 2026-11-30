using Task.Desktop.ViewModels;
using Task.Desktop.Work;

namespace Task.Desktop.Tests.Work;

public sealed partial class WorkHubViewModelTests
{
    [Fact]
    public async System.Threading.Tasks.Task SearchNavigation_RefreshesCatalogAndContactsBeforeSelecting()
    {
        var contact = new DesktopContact(Guid.NewGuid(), 1, "Contact", "Contact", null, null, "active", "active");
        var client = new FakeClient { Contacts = [contact] };
        using var hub = new WorkHubViewModel(client, ["FileCatalog.Read", "Contact.Read"]);
        hub.Activate(WorkHubArea.Catalog);
        await hub.OpenSearchObjectAsync("catalog_item", FakeClient.ItemId);
        Assert.Equal(FakeClient.ItemId, hub.SelectedCatalogItem?.Id);
        hub.Activate(WorkHubArea.Contacts);
        var calls = client.ContactDetailCalls;
        await hub.OpenSearchObjectAsync("contact", contact.Id);
        Assert.True(client.ContactDetailCalls > calls);
        Assert.Equal(contact.Id, hub.SelectedContact?.Id);
    }
    [Fact]
    public async System.Threading.Tasks.Task ModeSwitchCancel_PreservesSettingsAndContactDrafts()
    {
        using var work = new WorkHubViewModel(new FakeClient(), ["Settings.ReadOwn", "Settings.UpdateOwn"]);
        work.Activate(WorkHubArea.Settings);
        await Eventually(() => work.SaveUserSettingsCommand.CanExecute(null));
        work.DefaultTaskDurationMinutes = 105;
        work.NewContactFirstName = "Черновик";
        Assert.True(work.HasProfileDraft);
        using var shell = new MainWindowViewModel(null, null, workHub: work);
        await ApplicationModeTests.AssertCancelledAsync(shell);
        Assert.Equal(105, work.DefaultTaskDurationMinutes);
        Assert.Equal("Черновик", work.NewContactFirstName);
        Assert.True(work.HasProfileDraft);
    }
    [Fact]
    public async System.Threading.Tasks.Task CatalogScenarioCreatesLocationAndOpensOnlyResolvedPath()
    {
        var client = new FakeClient(); var files = new RecordingFiles();
        using var vm = new WorkHubViewModel(client,
            ["FileCatalog.Read", "FileCatalog.Create", "FileLocation.Update", "FileReference.Open"], files);
        vm.Activate(WorkHubArea.Catalog);
        await Eventually(() => vm.Catalog.Count == 1);
        vm.NewItemName = "Contract";
        await vm.CreateCatalogItemCommand.ExecuteAsync();
        vm.NewItemPath = @"C:\Work\contract.docx";
        await vm.AddLocationCommand.ExecuteAsync();
        Assert.Equal("Расположение файла сохранено.", vm.Message);
        await vm.OpenFileCommand.ExecuteAsync();

        Assert.Equal(@"C:\Work\contract.docx", files.OpenedPath);
        Assert.Equal(2, vm.Catalog.Count);
        Assert.Equal("Расположение файла сохранено.", client.LocationMessage);
    }

    [Fact]
    public async System.Threading.Tasks.Task SearchResultRaisesTypedNavigationRequest()
    {
        var client = new FakeClient(); using var vm = new WorkHubViewModel(client, ["Search.Use"]);
        vm.Activate(WorkHubArea.Search); vm.SearchQuery = "alpha";
        await vm.SearchCommand.ExecuteAsync();
        var opened = (Type: "", Id: Guid.Empty);
        vm.OpenObjectRequested += (type, id) => opened = (type, id);
        await vm.OpenSearchResultCommand.ExecuteAsync(Assert.Single(vm.SearchResults));
        Assert.Equal(("task", FakeClient.TaskId), opened);
    }

    [Fact]
    public async System.Threading.Tasks.Task SearchPresentationGroupsAndHighlightsOnlyAuthorizedResults()
    {
        using var vm = new WorkHubViewModel(new FakeClient(), ["Search.Use"]);
        vm.Activate(WorkHubArea.Search);
        vm.SearchQuery = "pha";

        await vm.SearchCommand.ExecuteAsync();

        var group = Assert.Single(vm.SearchGroups);
        Assert.Equal("Задачи", group.Title);
        var hit = Assert.Single(group.Items);
        Assert.Equal("Al", hit.TitlePrefix);
        Assert.Equal("pha", hit.TitleMatch, ignoreCase: true);
        Assert.Equal(1, vm.SearchResultCount);
        Assert.Contains("область доступа проверена сервером", vm.SearchSummaryText);
    }

    [Fact]
    public async System.Threading.Tasks.Task SearchPageSeparatesUnsubmittedQueryLoadingAndEmptyFilter()
    {
        var response = new TaskCompletionSource<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>>();
        using var vm = new WorkHubViewModel(new FakeClient { SearchHandler = (_, _) => response.Task }, ["Search.Use"]);
        vm.Activate(WorkHubArea.Search);
        Assert.Equal("Введите поисковый запрос", vm.SearchPageNotice?.Title);

        vm.SearchQuery = "alpha";
        Assert.Equal("Запрос готов", vm.SearchPageNotice?.Title);
        var request = vm.SearchCommand.ExecuteAsync();
        Assert.Equal("Ищем совпадения…", vm.SearchPageNotice?.Title);
        response.SetResult(new DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.Succeeded(
            [new(FakeClient.TaskId, "task", "Alpha", null, 1, DateTimeOffset.UtcNow)]));
        await request;
        Assert.Null(vm.SearchPageNotice);

        vm.SearchTypeFilter = "Проекты";
        Assert.Equal("Ищем совпадения…", vm.SearchPageNotice?.Title);
        await vm.PendingFilterSearch;
        Assert.Empty(vm.SearchResults);
        vm.SearchTypeFilter = "Все";
        await vm.PendingFilterSearch;
        Assert.Null(vm.SearchPageNotice);
        vm.UpdateCapabilities([]);
        Assert.Equal("Поиск недоступен для вашей роли", vm.SearchPageNotice?.Title);
        Assert.Empty(vm.SearchGroups);
    }

    [Fact]
    public async System.Threading.Tasks.Task SearchPageDistinguishesNoMatchesFromRequestFailure()
    {
        DesktopWorkResult<IReadOnlyList<DesktopSearchResult>> result =
            new DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.Succeeded([]);
        using var vm = new WorkHubViewModel(new FakeClient { SearchHandler = (_, _) => System.Threading.Tasks.Task.FromResult(result) }, ["Search.Use"]);
        vm.Activate(WorkHubArea.Search);
        vm.SearchQuery = "alpha";
        await vm.SearchCommand.ExecuteAsync();
        Assert.Equal("Ничего не найдено", vm.SearchPageNotice?.Title);

        result = new DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.Forbidden();
        await vm.SearchCommand.ExecuteAsync();
        Assert.Equal("Не удалось завершить поиск", vm.SearchPageNotice?.Title);
        Assert.Contains("Недостаточно прав", vm.SearchPageNotice?.Body);
        vm.SearchQuery = "beta";
        Assert.Equal("Запрос готов", vm.SearchPageNotice?.Title);
    }

    [Fact]
    public async System.Threading.Tasks.Task FailedRepeatSearchKeepsConfirmedRowsButDisablesOpeningOffline()
    {
        DesktopWorkResult<IReadOnlyList<DesktopSearchResult>> result =
            new DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.Succeeded(
                [new(FakeClient.TaskId, "task", "Alpha", null, 1, DateTimeOffset.UtcNow)]);
        using var vm = new WorkHubViewModel(new FakeClient { SearchHandler = (_, _) => System.Threading.Tasks.Task.FromResult(result) }, ["Search.Use"]);
        vm.Activate(WorkHubArea.Search);
        vm.SearchQuery = "alpha";
        await vm.SearchCommand.ExecuteAsync();
        var confirmed = Assert.Single(vm.SearchResults);

        result = new DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.ServerUnavailable();
        await vm.SearchCommand.ExecuteAsync();
        Assert.Equal("Сервер недоступен", vm.SearchPageNotice?.Title);
        Assert.Equal(confirmed, Assert.Single(vm.SearchResults));
        Assert.False(vm.OpenSearchResultCommand.CanExecute(confirmed));
        Assert.False(vm.SearchCommand.CanExecute(null));

        vm.UpdateSessionState(false);
        Assert.Equal("Сессия завершена", vm.SearchPageNotice?.Title);
        Assert.Empty(vm.SearchResults);
    }

    [Fact]
    public async System.Threading.Tasks.Task SuccessfulSearchClearsStaleValidationFeedback()
    {
        using var vm = new WorkHubViewModel(new FakeClient(), ["Search.Use"]);
        vm.Activate(WorkHubArea.Search);
        await Eventually(() => vm.Message == "Введите запрос длиной не менее двух символов.");

        vm.SearchQuery = "alpha";
        await vm.SearchCommand.ExecuteAsync();

        Assert.Null(vm.Message);
        Assert.Equal(WorkHubFeedbackKind.None, vm.FeedbackKind);
    }

    [Fact]
    public async System.Threading.Tasks.Task SuccessfulRefreshClearsStaleServerUnavailableFeedback()
    {
        var callCount = 0;
        var client = new FakeClient
        {
            CatalogHandler = _ => System.Threading.Tasks.Task.FromResult<DesktopWorkResult<IReadOnlyList<DesktopCatalogItem>>>(
                callCount++ == 0
                    ? new DesktopWorkResult<IReadOnlyList<DesktopCatalogItem>>.ServerUnavailable()
                    : new DesktopWorkResult<IReadOnlyList<DesktopCatalogItem>>.Succeeded([])),
        };
        using var vm = new WorkHubViewModel(client, ["FileCatalog.Read"]);
        vm.Activate(WorkHubArea.Catalog);
        await Eventually(() => vm.FeedbackKind == WorkHubFeedbackKind.Error);

        vm.UpdateConnectivity(true);
        await vm.RefreshCommand.ExecuteAsync();

        Assert.Null(vm.Message);
        Assert.Equal(WorkHubFeedbackKind.None, vm.FeedbackKind);
    }

    [Fact]
    public async System.Threading.Tasks.Task OfflineSearchKeepsConfirmedResultsAndBlocksNewRequest()
    {
        using var vm = new WorkHubViewModel(new FakeClient(), ["Search.Use"]);
        vm.Activate(WorkHubArea.Search);
        vm.SearchQuery = "alpha";
        await vm.SearchCommand.ExecuteAsync();

        vm.UpdateConnectivity(false);

        Assert.Single(vm.SearchResults);
        Assert.False(vm.SearchCommand.CanExecute(null));
        Assert.True(vm.IsOffline);
        Assert.Contains("подтверждённого кэша", vm.SearchSummaryText);
    }

    [Fact]
    public void MissingCapabilityProducesLimitedRoleStateWithoutCounts()
    {
        using var vm = new WorkHubViewModel(new FakeClient(), []);

        vm.Activate(WorkHubArea.Search);

        Assert.True(vm.IsLimitedRole);
        Assert.False(vm.SearchCommand.CanExecute(null));
        Assert.Contains("Ограниченная роль", vm.AccessText);
        Assert.Empty(vm.SearchResults);
    }

    [Fact]
    public async System.Threading.Tasks.Task NotificationCommandsMaintainUnreadCount()
    {
        var client = new FakeClient(); using var vm = new WorkHubViewModel(client, ["Notification.ReadOwn"]);
        vm.Activate(WorkHubArea.Notifications);
        await Eventually(() => vm.Notifications.Count == 2);
        Assert.Equal(2, vm.UnreadCount);
        Assert.Equal("Информационное", vm.Notifications[0].SeverityLabel);
        Assert.Equal("Важное", vm.Notifications[1].SeverityLabel);
        Assert.Equal(2, vm.VisibleNotifications.Count);
        var opened = (Type: "", Id: Guid.Empty);
        vm.OpenObjectRequested += (type, id) => opened = (type, id);
        await vm.OpenNotificationSourceCommand.ExecuteAsync(vm.Notifications[0]);
        Assert.Equal(("task", FakeClient.TaskId), opened);
        await vm.MarkReadCommand.ExecuteAsync();
        Assert.Equal(1, vm.UnreadCount);
        Assert.Single(vm.VisibleNotifications);
        await vm.MarkAllReadCommand.ExecuteAsync();
        Assert.Equal(0, vm.UnreadCount);
        Assert.Empty(vm.VisibleNotifications);
    }

    [Fact]
    public async System.Threading.Tasks.Task ArchiveAndTrashUseDedicatedServerLifecycleAndRestore()
    {
        var client = new FakeClient(); using var vm = new WorkHubViewModel(client,
            ["History.Read", "Archive.Restore", "Trash.Read", "Trash.Restore"]);
        vm.Activate(WorkHubArea.Archive);
        await Eventually(() => vm.LifecycleItems.Count == 1);
        Assert.Equal("Архив", vm.AreaTitle);
        await vm.RestoreLifecycleItemCommand.ExecuteAsync(vm.LifecycleItems[0]);
        Assert.Empty(vm.LifecycleItems);
        Assert.Equal(FakeClient.ArchivedId, client.RestoredArchiveId);

        vm.Activate(WorkHubArea.Trash);
        await Eventually(() => vm.LifecycleItems.Count == 1);
        Assert.Contains("Автоматическое удаление метаданных", vm.LifecycleItems[0].RetentionText);
        await vm.RestoreLifecycleItemCommand.ExecuteAsync(vm.LifecycleItems[0]);
        Assert.Equal(FakeClient.TrashedId, client.RestoredTrashId);
    }

    [Fact]
    public async System.Threading.Tasks.Task FailedTrashLoadDoesNotDisplayPreviousArchiveRecords()
    {
        var response = new TaskCompletionSource<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>>();
        var client = new FakeClient { TrashHandler = _ => response.Task };
        using var vm = new WorkHubViewModel(client, ["History.Read", "Archive.Restore", "Trash.Read", "Trash.Restore"]);
        vm.Activate(WorkHubArea.Archive);
        await Eventually(() => !vm.IsLoading && vm.SelectedLifecycleItem?.ObjectId == FakeClient.ArchivedId);

        vm.Activate(WorkHubArea.Trash);
        Assert.Empty(vm.VisibleLifecycleItems);
        Assert.Null(vm.SelectedLifecycleItem);
        Assert.False(vm.RestoreLifecycleItemCommand.CanExecute(null));

        response.SetResult(new DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>.MalformedResponse());
        await Eventually(() => !vm.IsLoading && vm.IsFeedbackError);
        Assert.Empty(vm.VisibleLifecycleItems);
        Assert.Null(vm.SelectedLifecycleItem);
        Assert.Equal("Записи недоступны", vm.LifecycleEmptyTitle);
        Assert.False(vm.RestoreLifecycleItemCommand.CanExecute(null));
    }

    [Fact]
    public async System.Threading.Tasks.Task LifecycleDiscardsRowsAndSelectionWhenReadAccessEnds()
    {
        using var vm = new WorkHubViewModel(new FakeClient(), ["Trash.Read", "Trash.Restore"]);
        vm.Activate(WorkHubArea.Trash);
        await Eventually(() => vm.SelectedLifecycleItem?.ObjectId == FakeClient.TrashedId);

        vm.UpdateCapabilities([]);
        Assert.True(vm.IsLimitedRole);
        Assert.Empty(vm.VisibleLifecycleItems);
        Assert.Null(vm.SelectedLifecycleItem);
        Assert.False(vm.RestoreLifecycleItemCommand.CanExecute(null));
    }

    [Fact]
    public async System.Threading.Tasks.Task SettingsLoadAndSaveOnlyThroughCapabilityGuardedApi()
    {
        var client = new FakeClient(); using var vm = new WorkHubViewModel(client,
            ["Settings.ReadOwn", "Settings.UpdateOwn", "Organization.Read", "Organization.Update"]);
        vm.Activate(WorkHubArea.Settings);
        await Eventually(() => vm.SaveUserSettingsCommand.CanExecute(null) && vm.SaveOrganizationSettingsCommand.CanExecute(null));
        Assert.Equal("ru-RU", vm.UserLanguage);
        vm.DefaultTaskDurationMinutes = 90;
        vm.DesktopNotificationsEnabled = false;
        vm.TrashRetentionDays = 45;

        await vm.SaveUserSettingsCommand.ExecuteAsync();
        await vm.SaveNotificationPreferencesCommand.ExecuteAsync();
        await vm.SaveOrganizationSettingsCommand.ExecuteAsync();

        Assert.Equal(90, client.SavedUserSettings?.DefaultTaskDurationMinutes);
        Assert.False(client.SavedNotificationPreferences?.DesktopEnabled);
        Assert.Equal(45, client.SavedOrganizationSettings?.TrashRetentionDays);
    }

    [Fact]
    public async System.Threading.Tasks.Task DiscardRestoresOnlyTheActiveSettingsSectionWithoutSaving()
    {
        var client = new FakeClient();
        using var vm = new WorkHubViewModel(client, ["Settings.ReadOwn", "Settings.UpdateOwn", "Organization.Read", "Organization.Update"]);
        vm.Activate(WorkHubArea.Settings);
        await Eventually(() => vm.HasCurrentSettingsSnapshot && !vm.IsLoading);

        var originalSnooze = vm.DefaultSnoozeMinutes;
        vm.DefaultTaskDurationMinutes = 90;
        vm.DefaultSnoozeMinutes = originalSnooze + 10;
        vm.TrashRetentionDays = 45;
        Assert.False(vm.RefreshCommand.CanExecute(null));

        vm.SettingsSection = "Уведомления";
        Assert.True(vm.HasCurrentSettingsDraft);
        Assert.True(vm.DiscardCurrentSettingsDraft());
        Assert.Equal(originalSnooze, vm.DefaultSnoozeMinutes);
        Assert.False(vm.HasCurrentSettingsDraft);
        Assert.Equal(90, vm.DefaultTaskDurationMinutes);
        Assert.Equal(45, vm.TrashRetentionDays);
        Assert.True(vm.HasSettingsDraft);
        Assert.Null(client.SavedNotificationPreferences);

        vm.SettingsSection = "Подключение и сервер";
        Assert.True(vm.DiscardCurrentSettingsDraft());
        Assert.Equal(30, vm.TrashRetentionDays);
        Assert.Null(client.SavedOrganizationSettings);

        vm.SettingsSection = "Профиль";
        Assert.True(vm.DiscardCurrentSettingsDraft());
        Assert.Equal(60, vm.DefaultTaskDurationMinutes);
        Assert.False(vm.HasSettingsDraft);
        Assert.True(vm.RefreshCommand.CanExecute(null));
        Assert.Null(client.SavedUserSettings);
    }

    [Fact]
    public async System.Threading.Tasks.Task NetworkLoss_PreservesSettingsDraftAndBlocksServerWritesUntilReconnect()
    {
        var client = new FakeClient();
        using var vm = new WorkHubViewModel(client, ["Settings.ReadOwn", "Settings.UpdateOwn"]);
        vm.Activate(WorkHubArea.Settings);
        await Eventually(() => vm.SaveUserSettingsCommand.CanExecute(null));
        vm.DefaultTaskDurationMinutes = 105;

        vm.UpdateConnectivity(false);
        Assert.Equal(105, vm.DefaultTaskDurationMinutes);
        Assert.False(vm.SaveUserSettingsCommand.CanExecute(null));
        Assert.Contains("действия записи отключены", vm.Message);

        vm.UpdateConnectivity(true);
        Assert.True(vm.SaveUserSettingsCommand.CanExecute(null));
        Assert.Null(client.SavedUserSettings);
    }

    [Theory]
    [InlineData(@"C:\Temp\setup.exe")]
    [InlineData("relative.docx")]
    [InlineData("https://example.test/document")]
    public void FileAdapterRejectsExecutableAndNonFileLocations(string path)
    {
        var result = new WindowsFileAccessAdapter().Open(path);
        Assert.Equal(FileOpenStatus.Rejected, result.Status);
    }

    [Fact]
    public void CapabilityRefreshRevokesPresentationActionsImmediately()
    {
        using var vm = new WorkHubViewModel(new FakeClient(), ["FileCatalog.Read", "FileCatalog.Create"]);
        vm.Activate(WorkHubArea.Catalog); vm.NewItemName = "Draft";
        Assert.True(vm.CreateCatalogItemCommand.CanExecute(null));
        vm.UpdateCapabilities(["FileCatalog.Read"]);
        Assert.False(vm.CreateCatalogItemCommand.CanExecute(null));
    }

    [Fact]
    public async System.Threading.Tasks.Task AreaChange_LoadsNewAreaAfterCancelledRefreshReleasesCommand()
    {
        var catalogEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCatalog = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new FakeClient
        {
            CatalogHandler = async cancellationToken =>
            {
                catalogEntered.SetResult();
                await releaseCatalog.Task;
                cancellationToken.ThrowIfCancellationRequested();
                return new DesktopWorkResult<IReadOnlyList<DesktopCatalogItem>>.Succeeded([]);
            },
            Contacts = [new(Guid.NewGuid(), 1, "Contact", "Test", null, null, "active", "active")],
        };
        using var vm = new WorkHubViewModel(client, ["FileCatalog.Read", "Contact.Read"]);

        vm.Activate(WorkHubArea.Catalog);
        await catalogEntered.Task;
        vm.Activate(WorkHubArea.Contacts);
        releaseCatalog.SetResult();

        await Eventually(() => client.ContactCallCount == 1 && vm.Contacts.Count == 1);
        Assert.Equal(WorkHubArea.Contacts, vm.Area);
        Assert.Equal("Contact", Assert.Single(vm.Contacts).DisplayName);
    }

    [Fact]
    public async System.Threading.Tasks.Task NotificationEmptyRequiresConfirmedReadAndRecoversAfterDenial()
    {
        DesktopWorkResult<IReadOnlyList<DesktopNotification>> result = new DesktopWorkResult<IReadOnlyList<DesktopNotification>>.Succeeded([]);
        using var vm = new WorkHubViewModel(new FakeClient { NotificationHandler = _ => System.Threading.Tasks.Task.FromResult(result) }, ["Notification.ReadOwn"]);
        Assert.False(vm.ShowNotificationEmpty);
        await vm.EnsureNotificationsAsync();
        Assert.True(vm.ShowNotificationEmpty);
        result = new DesktopWorkResult<IReadOnlyList<DesktopNotification>>.Forbidden();
        await vm.EnsureNotificationsAsync();
        Assert.False(vm.ShowNotificationEmpty);
        Assert.True(vm.HasFeedback);
        result = new DesktopWorkResult<IReadOnlyList<DesktopNotification>>.Succeeded([]);
        await vm.EnsureNotificationsAsync();
        Assert.True(vm.ShowNotificationEmpty);
        vm.UpdateCapabilities([]);
        Assert.False(vm.ShowNotificationEmpty);
    }

    [Fact]
    public async System.Threading.Tasks.Task NotificationRefreshCannotRestoreContentAfterReadPermissionIsRevoked()
    {
        var pending = new TaskCompletionSource<DesktopWorkResult<IReadOnlyList<DesktopNotification>>>();
        var client = new FakeClient { NotificationHandler = _ => pending.Task };
        using var vm = new WorkHubViewModel(client, ["Notification.ReadOwn"]);
        var refresh = vm.EnsureNotificationsAsync(); vm.UpdateCapabilities([]);
        pending.SetResult(new DesktopWorkResult<IReadOnlyList<DesktopNotification>>.Succeeded([new(Guid.NewGuid(), 1, "task_assigned", "Private", "Body", "info", "delivered", Guid.NewGuid(), DateTimeOffset.UtcNow)]));
        await refresh; Assert.Empty(vm.Notifications); Assert.Equal(0, vm.UnreadCount);
        Assert.False(vm.OpenNotificationSourceCommand.CanExecute(new DesktopNotification(Guid.NewGuid(), 1, "task_assigned", "Private", "Body", "info", "delivered", Guid.NewGuid(), DateTimeOffset.UtcNow)));
    }
    [Fact]
    public async System.Threading.Tasks.Task NotificationSourceUnderstandsExistingUnderscoreTypes()
    {
        using var vm = new WorkHubViewModel(new FakeClient(), ["Notification.ReadOwn"]);
        var id = Guid.NewGuid(); string? openedType = null; Guid? openedId = null;
        vm.OpenObjectRequested += (type, value) => { openedType = type; openedId = value; };
        await vm.OpenNotificationSourceCommand.ExecuteAsync(new DesktopNotification(Guid.NewGuid(), 1, "task_assigned", "Task", "Body", "info", "delivered", id, DateTimeOffset.UtcNow));
        Assert.Equal("task", openedType); Assert.Equal(id, openedId);
    }

    private static async System.Threading.Tasks.Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 50 && !condition(); i++) await System.Threading.Tasks.Task.Delay(10);
        Assert.True(condition());
    }

    private sealed class RecordingFiles : IFileAccessAdapter
    {
        public string? OpenedPath { get; private set; }
        public FileOpenResult Open(string path) { OpenedPath = path; return new(FileOpenStatus.Opened, "Открыто"); }
    }

    internal sealed partial class FakeClient : IDesktopWorkApiClient, IDesktopReminderApiClient
    {
        public Func<CancellationToken, System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopNotification>>>>? NotificationHandler { get; init; }
        public static readonly Guid ItemId = Guid.NewGuid();
        public static readonly Guid TaskId = Guid.NewGuid();
        public static readonly Guid ArchivedId = Guid.NewGuid();
        public static readonly Guid TrashedId = Guid.NewGuid();
        public string? LocationMessage { get; private set; }
        public Func<CancellationToken, System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>>>? TrashHandler { get; init; }
        public Guid? RestoredArchiveId { get; private set; }
        public Guid? RestoredTrashId { get; private set; }
        public DesktopUserSettings? SavedUserSettings { get; private set; }
        public DesktopNotificationPreferences? SavedNotificationPreferences { get; private set; }
        public DesktopOrganizationSettings? SavedOrganizationSettings { get; private set; }
        public Func<CancellationToken, System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopCatalogItem>>>>? CatalogHandler { get; init; }
        public IReadOnlyList<DesktopContact> Contacts { get; init; } = [];
        public int ContactCallCount { get; private set; }
        public Func<string, CancellationToken, System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>>>? SearchHandler { get; init; }
        public int SearchCallCount { get; private set; }
        private readonly List<DesktopCatalogItem> _catalog = [new(ItemId, 1, "Plan", "file_reference", null, ".docx", "active")];
        public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopCatalogItem>>> GetCatalogAsync(CancellationToken cancellationToken = default) => CatalogHandler is null ? Ok<IReadOnlyList<DesktopCatalogItem>>(_catalog.ToArray()) : CatalogHandler(cancellationToken);
        public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopContact>>> GetContactsAsync(CancellationToken cancellationToken = default) { ContactCallCount++; return Ok(Contacts); }
        public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopNotification>>> GetNotificationsAsync(CancellationToken cancellationToken = default) => NotificationHandler?.Invoke(cancellationToken) ?? Ok<IReadOnlyList<DesktopNotification>>([new(Guid.NewGuid(), 1, "task.assigned", "One", "Body", "info", "delivered", TaskId, DateTimeOffset.UtcNow), new(Guid.NewGuid(), 1, "system.info", "Two", "Body", "warning", "delivered", null, DateTimeOffset.UtcNow)]);
        public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>> SearchAsync(string query, CancellationToken cancellationToken = default)
        {
            SearchCallCount++;
            return SearchHandler?.Invoke(query, cancellationToken) ?? Ok<IReadOnlyList<DesktopSearchResult>>([new(TaskId, "task", "Alpha", null, 1, DateTimeOffset.UtcNow)]);
        }
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> CreateCatalogItemAsync(string name, string itemType, string? description, CancellationToken cancellationToken = default) => CreateCatalogItemAsync(name, itemType, description, null, cancellationToken);
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> CreateCatalogItemAsync(string name, string itemType, string? description, Guid? parentId, CancellationToken cancellationToken = default) { var item = new DesktopCatalogItem(Guid.NewGuid(), 1, name, itemType, description, null, "active", parentId); _catalog.Add(item); return Ok(item); }
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> MoveCatalogItemAsync(Guid id, long version, Guid? parentId, CancellationToken cancellationToken = default) { var item = _catalog.Single(i => i.Id == id) with { Version = version + 1, ParentId = parentId }; _catalog.RemoveAll(i => i.Id == id); _catalog.Add(item); return Ok(item); }
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopContact>> CreateContactAsync(string firstName, string? lastName, string displayName, CancellationToken cancellationToken = default) => Ok(new DesktopContact(Guid.NewGuid(), 1, displayName, firstName, lastName, null, "active", "active"));
        public System.Threading.Tasks.Task<DesktopWorkResult<bool>> AddLocationAsync(Guid itemId, long version, string rawPath, CancellationToken cancellationToken = default) { LocationMessage = "Расположение файла сохранено."; return Ok(true); }
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopFileLocation?>> ResolveLocationAsync(Guid itemId, CancellationToken cancellationToken = default) => Ok<DesktopFileLocation?>(new(Guid.NewGuid(), 1, "local_path", @"C:\Work\contract.docx", true));
        public System.Threading.Tasks.Task<DesktopWorkResult<bool>> MarkNotificationReadAsync(Guid notificationId, CancellationToken cancellationToken = default) => Ok(true);
        public System.Threading.Tasks.Task<DesktopWorkResult<bool>> MarkAllNotificationsReadAsync(IReadOnlyCollection<Guid> notificationIds, CancellationToken cancellationToken = default) => Ok(true);
        public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>> GetArchiveAsync(CancellationToken cancellationToken = default) => Ok<IReadOnlyList<DesktopLifecycleItem>>([new(ArchivedId, "project", "Archive project", 3, "archived", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null)]);
        public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>> GetTrashAsync(CancellationToken cancellationToken = default) => TrashHandler?.Invoke(cancellationToken) ?? Ok<IReadOnlyList<DesktopLifecycleItem>>([new(TrashedId, "task", "Deleted task", 4, "trashed", DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30))]);
        public System.Threading.Tasks.Task<DesktopWorkResult<bool>> RestoreArchiveAsync(Guid objectId, long version, CancellationToken cancellationToken = default) { RestoredArchiveId = objectId; return Ok(true); }
        public System.Threading.Tasks.Task<DesktopWorkResult<bool>> RestoreTrashAsync(Guid objectId, long version, CancellationToken cancellationToken = default) { RestoredTrashId = objectId; return Ok(true); }
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopUserSettings>> GetUserSettingsAsync(CancellationToken cancellationToken = default) => Ok(UserSettings());
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopUserSettings>> UpdateUserSettingsAsync(DesktopUserSettings settings, CancellationToken cancellationToken = default) { SavedUserSettings = settings; return Ok(settings with { Version = settings.Version + 1 }); }
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopNotificationPreferences>> GetNotificationPreferencesAsync(CancellationToken cancellationToken = default) => Ok(new DesktopNotificationPreferences(1, true, true, true, 15, null, null, null));
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopNotificationPreferences>> UpdateNotificationPreferencesAsync(DesktopNotificationPreferences preferences, CancellationToken cancellationToken = default) { SavedNotificationPreferences = preferences; return Ok(preferences with { Version = preferences.Version + 1 }); }
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopOrganizationSettings>> GetOrganizationSettingsAsync(CancellationToken cancellationToken = default) => Ok(OrganizationSettings());
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopOrganizationSettings>> UpdateOrganizationSettingsAsync(DesktopOrganizationSettings settings, CancellationToken cancellationToken = default) { SavedOrganizationSettings = settings; return Ok(settings with { Version = settings.Version + 1 }); }
        private static DesktopUserSettings UserSettings() => new(1, "ru-RU", "24h", 1, "09:00:00", "18:00:00", [6, 7], 60, 15, true, true, true, "show_actions");
        private static DesktopOrganizationSettings OrganizationSettings() => new(1, 30, 1095, 90, 90, 20, "09:00:00", "18:00:00", 1, 1048576);
        private static System.Threading.Tasks.Task<DesktopWorkResult<T>> Ok<T>(T value) => System.Threading.Tasks.Task.FromResult<DesktopWorkResult<T>>(new DesktopWorkResult<T>.Succeeded(value));
    }
}
