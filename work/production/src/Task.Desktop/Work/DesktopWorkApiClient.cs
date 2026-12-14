using System.Net;
using System.Net.Http;
using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Task.Desktop.Security;

namespace Task.Desktop.Work;

public sealed record DesktopCatalogItem(Guid Id, long Version, string Name, string ItemType,
    string? Description, string? FileExtension, string LifecycleState, Guid? ParentId = null)
{
    public string? WebUrl { get; init; }
    public string DeleteLabel => ItemType switch
    {
        "web_link" => "Удалить ссылку на сайт",
        "file_reference" => "Удалить ссылку на файл",
        "folder_reference" => "Удалить ссылку на папку",
        _ => "Удалить папку из каталога"
    };
    public string DeletedLabel => ItemType switch
    {
        "web_link" => "Ссылка на сайт удалена",
        "file_reference" => "Ссылка на файл удалена",
        "folder_reference" => "Ссылка на папку удалена",
        _ => "Папка удалена из каталога"
    };
    public string ItemTypeLabel => ItemType switch { "web_link" => "Сайт", "virtual_folder" => "Виртуальная папка", "folder_reference" => "Папка на диске", _ => "Файл" };
}
public sealed record DesktopContact(Guid Id, long Version, string DisplayName, string FirstName,
    string? LastName, string? Notes, string Status, string LifecycleState)
{
    public DesktopCompany? Company { get; init; }
    public bool IsPersonRecord => Company is null;
    public Task.Application.ProductData.CounterpartyProfile Profile { get; init; } = new();
}
public sealed record DesktopSearchResult(Guid ObjectId, string ObjectType, string Title,
    Guid? ParentObjectId, long Version, DateTimeOffset UpdatedAt, string? Description = null)
{
    public string TypeLabel => ObjectType switch
    {
        "task" => "Задача",
        "project" => "Проект",
        "calendar_event" => "Событие",
        "catalog_item" or "file_location" => "Файл",
        "contact" => "Контрагент",
        "company" => "Компания",
        "employee_profile" => "Сотрудник",
        "interaction" => "Взаимодействие",
        "network_resource" => "Сетевой ресурс",
        "notification" => "Уведомление",
        "inbox_item" => "Входящее",
        _ => "Объект",
    };

    public string GroupLabel => ObjectType switch
    {
        "task" or "calendar_event" => "Задачи",
        "project" => "Проекты",
        "catalog_item" or "file_location" => "Файлы",
        "contact" or "company" or "interaction" => "CRM",
        "employee_profile" => "Сотрудники",
        _ => "Прочее",
    };
}
public sealed record DesktopNotification(Guid Id, long Version, string NotificationType, string Title,
    string Body, string Severity, string Status, Guid? SourceObjectId, DateTimeOffset NotBefore, DateTimeOffset? ExpiresAt = null, string? SourceObjectType = null, Guid? ReminderId = null, DateTimeOffset? DeliveredAt = null)
{
    public bool IsUnread => Status is "pending" or "delivered";
    public bool CanSnooze => IsUnread && ReminderId is not null;
    public string SeverityLabel => Severity switch
    {
        "critical" => "Критическое",
        "warning" => "Важное",
        _ => "Информационное",
    };
    public string TimeText => NotBefore.ToLocalTime().ToString("dd MMM, HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
}
public sealed record DesktopFileLocation(Guid Id, long Version, string LocationType,
    string? RawPath, bool CanOpenOnDevice, bool IsPrimary = false, bool IsEnabled = true,
    int Priority = 0, Guid? NetworkResourceId = null, Guid? DeviceId = null)
{
    public bool IsPathVisible => !string.IsNullOrWhiteSpace(RawPath);
    public bool CanCopyPath => CanOpenOnDevice && IsEnabled && IsPathVisible && CatalogPathClipboard.IsAvailable(RawPath);
    public string PathLabel => IsPathVisible ? RawPath! : "Путь скрыт вашей областью доступа";
    public string TypeLabel => LocationType switch { "unc_path" => "Сетевое расположение", "mapped_drive" => "Подключённый диск", _ => "Локальный путь" };
    public string PrimaryLabel => IsPrimary ? "Основное" : "Дополнительное";
    public string EnabledLabel => IsEnabled ? "Включено" : "Отключено";
    public string ScopeLabel => LocationType == "unc_path" ? "Разрешённый сетевой ресурс" : CanOpenOnDevice ? "Доступно на этом компьютере" : "Доступ зависит от пользователя и компьютера";
    public override string ToString() => $"{PrimaryLabel} · {TypeLabel} · {PathLabel} · {EnabledLabel}";

}
public sealed record DesktopLifecycleItem(Guid ObjectId, string ObjectType, string Title,
    long Version, string LifecycleState, DateTimeOffset UpdatedAt, DateTimeOffset? ArchivedAt,
    DateTimeOffset? DeletedAt, DateTimeOffset? PurgeAfter, string LedgerStatus = "")
{
    public string TypeLabel => ObjectType switch
    {
        "task" => "Задача",
        "project" => "Проект",
        "calendar_event" => "Событие",
        "catalog_item" => "Файл",
        "contact" => "Контрагент",
        "company" => "Компания",
        "interaction" => "Взаимодействие",
        _ => "Объект",
    };
    public bool IsRetentionBlocked => LedgerStatus == "blocked_by_hold";
    public string LifecycleLabel => LifecycleState == "archived" ? "Archived" : "Trashed";
    public DateTimeOffset ChangedAt => ((LifecycleState == "archived" ? ArchivedAt : DeletedAt) ?? UpdatedAt).ToLocalTime();
    public string ChangedText => LifecycleState == "archived"
        ? $"Архивирован {ChangedAt:dd MMMM yyyy, HH:mm}"
        : $"Перемещён в корзину {ChangedAt:dd MMMM yyyy, HH:mm}";
    public string RetentionText => LedgerStatus == "personal" ? "Личная запись хранится до явного удаления метаданных приложения" : IsRetentionBlocked
        ? "Установлено юридическое удержание · срок удаления не наступит до снятия удержания"
        : PurgeAfter is { } purge
            ? $"Автоматическое удаление метаданных после {purge.ToLocalTime():dd MMMM yyyy}"
            : "Срок хранения определяется политикой организации";
}
public sealed record DesktopUserSettings(long Version, string Language, string TimeFormat,
    int FirstDayOfWeek, string WorkdayStart, string WorkdayEnd, IReadOnlyList<int> WeekendDays,
    int DefaultTaskDurationMinutes, int DefaultReminderOffsetMinutes, bool AutostartEnabled,
    bool AllowLocalPaths, bool ConfirmCatalogDelete, string MissingFileBehavior, string DateOnlyReminderTime = "09:00:00", string? TimeZone = null);
public sealed record DesktopNotificationPreferences(long Version, bool Enabled, bool DesktopEnabled,
    bool SoundEnabled, int DefaultSnoozeMinutes, string? QuietHoursStart, string? QuietHoursEnd,
    string? QuietHoursTimeZone);
public sealed record DesktopOrganizationSettings(long Version, int TrashRetentionDays,
    int HistoryRetentionDays, int ChangeFeedRetentionDays, int RecurrenceHorizonDays,
    int RecurrenceMinInstances, string DefaultWorkdayStart, string DefaultWorkdayEnd,
    int FirstDayOfWeek, int MaxRequestBytes);

public abstract record DesktopWorkResult<T>
{
    private DesktopWorkResult() { }
    public sealed record Succeeded(T Value, long? EntityVersion = null) : DesktopWorkResult<T>
    {
        public string? NextCursor { get; init; }
    }
    public sealed record AuthenticationFailure : DesktopWorkResult<T>;
    public sealed record Forbidden : DesktopWorkResult<T>;
    public sealed record NotFound : DesktopWorkResult<T>;
    public sealed record ValidationFailure(string Message) : DesktopWorkResult<T>;
    public sealed record Conflict : DesktopWorkResult<T>;
    public sealed record ServerUnavailable : DesktopWorkResult<T>;
    public sealed record MalformedResponse : DesktopWorkResult<T>;
}

public interface IDesktopWorkApiClient
{
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopCatalogItem>>> GetCatalogAsync(CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopContact>>> GetContactsAsync(CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopContact>>> GetContactsAsync(string? cursor, CancellationToken cancellationToken) => GetContactsAsync(cancellationToken);
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopNotification>>> GetNotificationsAsync(CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>> SearchAsync(string query, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>> SearchAsync(string query, string? cursor, CancellationToken cancellationToken) => SearchAsync(query, cancellationToken);
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>> SearchAsync(string query, DesktopSearchFilters filters, string? cursor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filters);
        cancellationToken.ThrowIfCancellationRequested();
        var error = filters.Serialize(out var parameters);
        // Legacy/personal adapters must never silently ignore requested server filters.
        return error is null && parameters.Length == 0 ? SearchAsync(query, cursor, cancellationToken)
            : System.Threading.Tasks.Task.FromResult<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>>(
                new DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.ValidationFailure(error ?? "Этот режим не поддерживает серверные фильтры поиска."));
    }
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> CreateCatalogItemAsync(string name, string itemType, string? description, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> CreateCatalogItemAsync(string name, string itemType, string? description, Guid? parentId, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> MoveCatalogItemAsync(Guid id, long version, Guid? parentId, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopContact>> CreateContactAsync(string firstName, string? lastName, string displayName, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<bool>> AddLocationAsync(Guid itemId, long version, string rawPath, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopFileLocation?>> ResolveLocationAsync(Guid itemId, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<bool>> MarkNotificationReadAsync(Guid notificationId, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<bool>> MarkAllNotificationsReadAsync(IReadOnlyCollection<Guid> notificationIds, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>> GetArchiveAsync(CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>> GetArchiveAsync(string? cursor, CancellationToken cancellationToken) => GetArchiveAsync(cancellationToken);
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>> GetTrashAsync(CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>> GetTrashAsync(string? cursor, CancellationToken cancellationToken) => GetTrashAsync(cancellationToken);
    System.Threading.Tasks.Task<DesktopWorkResult<bool>> RestoreArchiveAsync(Guid objectId, long version, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<bool>> RestoreTrashAsync(Guid objectId, long version, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<bool>> ChangeTrashStateAsync(string resource, Guid id, long version, bool restore, CancellationToken ct = default) =>
        System.Threading.Tasks.Task.FromResult<DesktopWorkResult<bool>>(new DesktopWorkResult<bool>.Forbidden());
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopUserSettings>> GetUserSettingsAsync(CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopUserSettings>> UpdateUserSettingsAsync(DesktopUserSettings settings, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopNotificationPreferences>> GetNotificationPreferencesAsync(CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopNotificationPreferences>> UpdateNotificationPreferencesAsync(DesktopNotificationPreferences preferences, CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopOrganizationSettings>> GetOrganizationSettingsAsync(CancellationToken cancellationToken = default);
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopOrganizationSettings>> UpdateOrganizationSettingsAsync(DesktopOrganizationSettings settings, CancellationToken cancellationToken = default);
}

public sealed partial class DesktopWorkApiClient : IDesktopWorkApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly DesktopAuthenticatedGetExecutor _executor;
    private readonly string _root;
    private readonly SessionService _sessionService;

    public DesktopWorkApiClient(HttpClient httpClient, Uri serverEndpoint, SessionService sessionService,
        DesktopConnectivityService? connectivity = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient); ArgumentNullException.ThrowIfNull(serverEndpoint); ArgumentNullException.ThrowIfNull(sessionService);
        if (!serverEndpoint.IsAbsoluteUri) throw new ArgumentException("The server endpoint must be absolute.", nameof(serverEndpoint));
        _executor = new(httpClient, sessionService, connectivity);
        _sessionService = sessionService;
        _root = serverEndpoint.AbsoluteUri.TrimEnd('/') + "/api/v1/";
    }

    public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopContact>>> GetContactsAsync(CancellationToken cancellationToken = default) =>
        GetContactsAsync(null, cancellationToken);
    public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopContact>>> GetContactsAsync(string? cursor, CancellationToken cancellationToken) =>
        GetPageAsync("contacts?limit=200", MapContact, cancellationToken, cursor);
    public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopNotification>>> GetNotificationsAsync(CancellationToken cancellationToken = default) =>
        GetNotificationPagesAsync(cancellationToken);
    public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>> GetArchiveAsync(CancellationToken cancellationToken = default) =>
        GetArchiveAsync(null, cancellationToken);
    public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>> GetArchiveAsync(string? cursor, CancellationToken cancellationToken) =>
        GetPageAsync("archive?limit=200", MapLifecycle, cancellationToken, cursor);
    public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>> GetTrashAsync(CancellationToken cancellationToken = default) =>
        GetTrashAsync(null, cancellationToken);
    public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopLifecycleItem>>> GetTrashAsync(string? cursor, CancellationToken cancellationToken) =>
        GetPageAsync("trash?limit=200", MapLifecycle, cancellationToken, cursor);

    public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>> SearchAsync(string query, CancellationToken cancellationToken = default) =>
        SearchAsync(query, null, cancellationToken);

    public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>> SearchAsync(string query, string? cursor, CancellationToken cancellationToken) =>
        SearchAsync(query, DesktopSearchFilters.Empty, cursor, cancellationToken);

    public async System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>> SearchAsync(string query, DesktopSearchFilters filters, string? cursor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filters);
        cancellationToken.ThrowIfCancellationRequested();
        query = query?.Trim() ?? string.Empty;
        if (query.Length is < 2 or > 200) return new DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.ValidationFailure("Введите от 2 до 200 символов.");
        if (filters.Serialize(out var parameters) is { } error)
            return new DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.ValidationFailure(error);
        if (cursor is { Length: < 1 or > 512 })
            return new DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.ValidationFailure("Недопустимый cursor поиска.");
        var path = "search?q=" + System.Uri.EscapeDataString(query) + (filters.Limit is null ? "&limit=100" : "");
        if (parameters.Length > 0) path += "&" + parameters;
        return await GetPageAsync(path, MapSearch, cancellationToken, cursor).ConfigureAwait(false);
    }

    public System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> CreateCatalogItemAsync(string name, string itemType, string? description, CancellationToken cancellationToken = default) =>
        CreateCatalogItemAsync(name, itemType, description, null, cancellationToken);

    public async System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> CreateCatalogItemAsync(string name, string itemType, string? description, Guid? parentId, CancellationToken cancellationToken = default)
    {
        name = name?.Trim() ?? string.Empty;
        if (name.Length is < 1 or > 500 || itemType is not ("file_reference" or "folder_reference" or "virtual_folder"))
            return new DesktopWorkResult<DesktopCatalogItem>.ValidationFailure("Проверьте название и тип записи.");
        var body = new JsonObject { ["name"] = name, ["itemType"] = itemType, ["description"] = NullIfWhiteSpace(description), ["sortOrder"] = 0, ["parentItemId"] = parentId };
        return await SendEntityAsync("catalog-items", HttpMethod.Post, body, MapCatalog, null, Key(), cancellationToken, catalog: true).ConfigureAwait(false);
    }

    public async System.Threading.Tasks.Task<DesktopWorkResult<DesktopContact>> CreateContactAsync(string firstName, string? lastName, string displayName, CancellationToken cancellationToken = default)
    {
        firstName = firstName?.Trim() ?? string.Empty; displayName = displayName?.Trim() ?? string.Empty;
        if (firstName.Length is < 1 or > 100 || displayName.Length is < 1 or > 300)
            return new DesktopWorkResult<DesktopContact>.ValidationFailure("Укажите имя и отображаемое имя контрагента.");
        var body = new JsonObject { ["firstName"] = firstName, ["lastName"] = NullIfWhiteSpace(lastName), ["displayName"] = displayName, ["status"] = "active" };
        return await SendEntityAsync("contacts", HttpMethod.Post, body, MapContact, null, Key(), cancellationToken).ConfigureAwait(false);
    }

    public async System.Threading.Tasks.Task<DesktopWorkResult<bool>> AddLocationAsync(Guid itemId, long version, string rawPath, CancellationToken cancellationToken = default)
    {
        rawPath = rawPath?.Trim() ?? string.Empty;
        if (itemId == Guid.Empty || version < 1 || rawPath.Length is < 3 or > 4096)
            return new DesktopWorkResult<bool>.ValidationFailure("Путь или версия записи некорректны.");
        var type = rawPath.StartsWith(@"\\", StringComparison.Ordinal) ? "unc_path" : "local_path";
        var body = new JsonObject { ["locationType"] = type, ["rawPath"] = rawPath, ["priority"] = 0, ["isEnabled"] = true, ["isPrimary"] = true };
        var result = await SendAsync($"catalog-items/{itemId:D}/locations", HttpMethod.Post, body, version, Key(), cancellationToken).ConfigureAwait(false);
        return result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.Created }
            ? new DesktopWorkResult<bool>.Succeeded(true) : Failure<bool>(result);
    }

    public async System.Threading.Tasks.Task<DesktopWorkResult<DesktopFileLocation?>> ResolveLocationAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        if (itemId == Guid.Empty) throw new ArgumentException("Identifier must not be empty.", nameof(itemId));
        var result = await SendAsync($"catalog-items/{itemId:D}/resolve-location", HttpMethod.Post, new JsonObject(), null, Key(), cancellationToken).ConfigureAwait(false);
        if (result is not AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.OK } response) return Failure<DesktopFileLocation?>(result);
        try
        {
            var node = JsonNode.Parse(response.Body)?["location"];
            if (node is null) return new DesktopWorkResult<DesktopFileLocation?>.Succeeded(null);
            return MapLocation(node) is { } location
                ? new DesktopWorkResult<DesktopFileLocation?>.Succeeded(location)
                : new DesktopWorkResult<DesktopFileLocation?>.MalformedResponse();
        }
        catch (JsonException) { return new DesktopWorkResult<DesktopFileLocation?>.MalformedResponse(); }
    }

    public System.Threading.Tasks.Task<DesktopWorkResult<bool>> MarkNotificationReadAsync(Guid notificationId, CancellationToken cancellationToken = default) =>
        SendBooleanAsync($"notifications/{notificationId:D}/read", new JsonObject(), null, null, cancellationToken);
    public System.Threading.Tasks.Task<DesktopWorkResult<bool>> MarkAllNotificationsReadAsync(IReadOnlyCollection<Guid> notificationIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notificationIds);
        if (notificationIds.Count is < 1 or > 500 || notificationIds.Any(id => id == Guid.Empty) || notificationIds.Distinct().Count() != notificationIds.Count)
            return System.Threading.Tasks.Task.FromResult<DesktopWorkResult<bool>>(new DesktopWorkResult<bool>.ValidationFailure("Выберите от 1 до 500 уникальных уведомлений."));
        var ids = new JsonArray(notificationIds.Select(id => JsonValue.Create(id)).ToArray<JsonNode?>());
        return SendBooleanAsync("notifications/read-all", new JsonObject { ["notificationIds"] = ids }, null, Key(), cancellationToken);
    }

    public System.Threading.Tasks.Task<DesktopWorkResult<bool>> RestoreArchiveAsync(Guid objectId, long version, CancellationToken cancellationToken = default) =>
        RestoreAsync("archive", objectId, version, false, cancellationToken);

    public System.Threading.Tasks.Task<DesktopWorkResult<bool>> RestoreTrashAsync(Guid objectId, long version, CancellationToken cancellationToken = default) =>
        RestoreAsync("trash", objectId, version, true, cancellationToken);

    public async System.Threading.Tasks.Task<DesktopWorkResult<bool>> ChangeTrashStateAsync(
        string resource, Guid id, long version, bool restore, CancellationToken ct = default)
    {
        if (resource == "inbox-items")
        {
            var status = restore ? "unprocessed" : "discarded";
            var changed = await SendAsync($"inbox-items/{id:D}", HttpMethod.Patch, new JsonObject { ["status"] = status }, version, null, ct).ConfigureAwait(false);
            if (changed is not AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.OK } responseItem)
                return Failure<bool>(changed);
            try
            {
                var item = JsonNode.Parse(responseItem.Body);
                if (Guid.TryParse(item?["id"]?.ToString(), out var itemId) && itemId == id && item?["status"]?.ToString() == status &&
                    item?["version"]?.GetValue<long>() == version + 1 && ReadVersion(responseItem.EntityTag) == version + 1)
                    return new DesktopWorkResult<bool>.Succeeded(true, version + 1);
            }
            catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException) { }
            return new DesktopWorkResult<bool>.MalformedResponse();
        }
        if (resource is not ("contacts" or "companies" or "projects" or "catalog-items" or "interactions") ||
            id == Guid.Empty || version is < 1 or >= int.MaxValue)
            return new DesktopWorkResult<bool>.ValidationFailure("Объект или версия некорректны.");
        var path = $"{resource}/{id:D}" + (restore ? "/restore" : "");
        var result = await SendAsync(path, restore ? HttpMethod.Post : HttpMethod.Delete,
            new JsonObject { ["expectedVersion"] = version }, version, restore ? Key() : null, ct).ConfigureAwait(false);
        if (result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.Conflict } blocked && ErrorCode(blocked.Body) == "COUNTERPARTY_IN_USE")
            return new DesktopWorkResult<bool>.ValidationFailure("Контрагент используется в связях, договорах или складских документах.");
        if (result is not AuthenticatedGetResult.Response response ||
            response.StatusCode != (restore ? HttpStatusCode.OK : HttpStatusCode.Accepted)) return Failure<bool>(result);
        try
        {
            var receipt = JsonNode.Parse(response.Body);
            var next = ReadVersion(response.EntityTag);
            if (next != version + 1 || receipt?["version"]?.GetValue<long>() != next ||
                !Guid.TryParse(receipt?[restore ? "id" : "objectId"]?.ToString(), out var confirmedId) || confirmedId != id ||
                (restore ? receipt?["lifecycleState"]?.ToString() is not ("active" or "archived")
                         : receipt?["lifecycleState"]?.ToString() != "trashed"))
                return new DesktopWorkResult<bool>.MalformedResponse();
            return new DesktopWorkResult<bool>.Succeeded(true, next);
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException)
        { return new DesktopWorkResult<bool>.MalformedResponse(); }
    }

    public System.Threading.Tasks.Task<DesktopWorkResult<DesktopUserSettings>> GetUserSettingsAsync(CancellationToken cancellationToken = default) =>
        GetEntityAsync("settings/me", MapUserSettings, cancellationToken);

    public System.Threading.Tasks.Task<DesktopWorkResult<DesktopNotificationPreferences>> GetNotificationPreferencesAsync(CancellationToken cancellationToken = default) =>
        GetEntityAsync("notifications/preferences", MapNotificationPreferences, cancellationToken);

    public System.Threading.Tasks.Task<DesktopWorkResult<DesktopOrganizationSettings>> GetOrganizationSettingsAsync(CancellationToken cancellationToken = default) =>
        GetEntityAsync("settings/organization", MapOrganizationSettings, cancellationToken);

    public System.Threading.Tasks.Task<DesktopWorkResult<DesktopUserSettings>> UpdateUserSettingsAsync(DesktopUserSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Version is < 1 or > int.MaxValue || settings.Language.Trim().Length is < 2 or > 16 ||
            settings.TimeFormat is not ("12h" or "24h") || settings.FirstDayOfWeek is < 1 or > 7 ||
            !TimeOnly.TryParse(settings.WorkdayStart, out _) || !TimeOnly.TryParse(settings.WorkdayEnd, out _) ||
            settings.WeekendDays.Count is < 1 or > 6 || settings.WeekendDays.Distinct().Count() != settings.WeekendDays.Count ||
            settings.WeekendDays.Any(day => day is < 1 or > 7) || settings.DefaultTaskDurationMinutes is < 5 or > 1440 ||
            settings.DefaultReminderOffsetMinutes is < 0 or > 525600 || !TimeOnly.TryParse(settings.DateOnlyReminderTime, out _) ||
            settings.MissingFileBehavior is not ("show_actions" or "keep_inactive" or "prompt_relink"))
            return System.Threading.Tasks.Task.FromResult<DesktopWorkResult<DesktopUserSettings>>(new DesktopWorkResult<DesktopUserSettings>.ValidationFailure("Проверьте значения личных настроек."));
        var body = new JsonObject
        {
            ["language"] = settings.Language,
            ["timeFormat"] = settings.TimeFormat,
            ["firstDayOfWeek"] = settings.FirstDayOfWeek,
            ["workdayStart"] = settings.WorkdayStart,
            ["workdayEnd"] = settings.WorkdayEnd,
            ["weekendDays"] = new JsonArray(settings.WeekendDays.Select(day => JsonValue.Create(day)).ToArray<JsonNode?>()),
            ["defaultTaskDurationMinutes"] = settings.DefaultTaskDurationMinutes,
            ["defaultReminderOffsetMinutes"] = settings.DefaultReminderOffsetMinutes,
            ["dateOnlyReminderTime"] = settings.DateOnlyReminderTime,
            ["autostartEnabled"] = settings.AutostartEnabled,
            ["allowLocalPaths"] = settings.AllowLocalPaths,
            ["confirmCatalogDelete"] = settings.ConfirmCatalogDelete,
            ["missingFileBehavior"] = settings.MissingFileBehavior,
        };
        return SendEntityAsync("settings/me", HttpMethod.Patch, body, MapUserSettings, settings.Version, Key(), cancellationToken);
    }

    public System.Threading.Tasks.Task<DesktopWorkResult<DesktopNotificationPreferences>> UpdateNotificationPreferencesAsync(DesktopNotificationPreferences preferences, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var quietFields = new[] { preferences.QuietHoursStart, preferences.QuietHoursEnd, preferences.QuietHoursTimeZone };
        if (preferences.Version is < 1 or > int.MaxValue || preferences.DefaultSnoozeMinutes is < 1 or > 10080 ||
            quietFields.Any(string.IsNullOrWhiteSpace) != quietFields.All(string.IsNullOrWhiteSpace) ||
            (!string.IsNullOrWhiteSpace(preferences.QuietHoursStart) &&
             (!TimeOnly.TryParse(preferences.QuietHoursStart, out _) || !TimeOnly.TryParse(preferences.QuietHoursEnd, out _))))
            return System.Threading.Tasks.Task.FromResult<DesktopWorkResult<DesktopNotificationPreferences>>(new DesktopWorkResult<DesktopNotificationPreferences>.ValidationFailure("Проверьте настройки уведомлений и тихих часов."));
        var body = new JsonObject
        {
            ["enabled"] = preferences.Enabled,
            ["desktopEnabled"] = preferences.DesktopEnabled,
            ["soundEnabled"] = preferences.SoundEnabled,
            ["defaultSnoozeMinutes"] = preferences.DefaultSnoozeMinutes,
            ["quietHoursStart"] = NullIfWhiteSpace(preferences.QuietHoursStart),
            ["quietHoursEnd"] = NullIfWhiteSpace(preferences.QuietHoursEnd),
            ["quietHoursTimeZone"] = NullIfWhiteSpace(preferences.QuietHoursTimeZone),
        };
        return SendEntityAsync("notifications/preferences", HttpMethod.Put, body, MapNotificationPreferences, preferences.Version, Key(), cancellationToken);
    }

    public System.Threading.Tasks.Task<DesktopWorkResult<DesktopOrganizationSettings>> UpdateOrganizationSettingsAsync(DesktopOrganizationSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Version is < 1 or > int.MaxValue || settings.TrashRetentionDays < 1 || settings.HistoryRetentionDays < 1 ||
            settings.ChangeFeedRetentionDays < 1 || settings.RecurrenceHorizonDays < 1 || settings.RecurrenceMinInstances < 1 ||
            settings.FirstDayOfWeek is < 1 or > 7 || settings.MaxRequestBytes < 1 ||
            !TimeOnly.TryParse(settings.DefaultWorkdayStart, out _) || !TimeOnly.TryParse(settings.DefaultWorkdayEnd, out _))
            return System.Threading.Tasks.Task.FromResult<DesktopWorkResult<DesktopOrganizationSettings>>(new DesktopWorkResult<DesktopOrganizationSettings>.ValidationFailure("Проверьте значения настроек организации."));
        var body = new JsonObject
        {
            ["trashRetentionDays"] = settings.TrashRetentionDays,
            ["historyRetentionDays"] = settings.HistoryRetentionDays,
            ["changeFeedRetentionDays"] = settings.ChangeFeedRetentionDays,
            ["recurrenceHorizonDays"] = settings.RecurrenceHorizonDays,
            ["recurrenceMinInstances"] = settings.RecurrenceMinInstances,
            ["defaultWorkdayStart"] = settings.DefaultWorkdayStart,
            ["defaultWorkdayEnd"] = settings.DefaultWorkdayEnd,
            ["firstDayOfWeek"] = settings.FirstDayOfWeek,
            ["maxRequestBytes"] = settings.MaxRequestBytes,
        };
        return SendEntityAsync("settings/organization", HttpMethod.Patch, body, MapOrganizationSettings, settings.Version, Key(), cancellationToken);
    }

    private async System.Threading.Tasks.Task<DesktopWorkResult<bool>> RestoreAsync(string area, Guid objectId, long version, bool idempotent, CancellationToken cancellationToken)
    {
        if (objectId == Guid.Empty || version is < 1 or > int.MaxValue)
            return new DesktopWorkResult<bool>.ValidationFailure("Объект или его версия некорректны.");
        var body = new JsonObject { ["expectedVersion"] = version };
        var result = await SendAsync($"{area}/{objectId:D}/restore", HttpMethod.Post, body, version, idempotent ? Key() : null, cancellationToken).ConfigureAwait(false);
        return result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.OK }
            ? new DesktopWorkResult<bool>.Succeeded(true) : Failure<bool>(result);
    }

    private async System.Threading.Tasks.Task<DesktopWorkResult<T>> GetEntityAsync<T>(string path, Func<JsonNode, T?> map, CancellationToken cancellationToken, string? cursor = null) where T : class
    {
        var result = await _executor.GetAsync(Uri(path), Correlation(), cancellationToken).ConfigureAwait(false);
        if (result is not AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.OK } response) return Failure<T>(result);
        try { return JsonNode.Parse(response.Body) is { } node && map(node) is { } entity ? new DesktopWorkResult<T>.Succeeded(entity, ReadVersion(response.EntityTag)) : new DesktopWorkResult<T>.MalformedResponse(); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return new DesktopWorkResult<T>.MalformedResponse(); }
    }

    private async System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<T>>> GetPageAsync<T>(string path, Func<JsonNode, T?> map, CancellationToken cancellationToken, string? cursor = null) where T : class
    {
        var result = await _executor.GetAsync(Uri(path + (cursor is null ? "" : "&cursor=" + System.Uri.EscapeDataString(cursor))), Correlation(), cancellationToken).ConfigureAwait(false);
        if (result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.Gone } expired
            && ErrorCode(expired.Body) == "SEARCH_CURSOR_EXPIRED") return new DesktopWorkResult<IReadOnlyList<T>>.Conflict();
        if (path.StartsWith("search?", StringComparison.Ordinal) && result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.BadRequest } invalid
            && ErrorCode(invalid.Body) == "SEARCH_CURSOR_INVALID") return new DesktopWorkResult<IReadOnlyList<T>>.Conflict();
        if (result is not AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.OK } response) return Failure<IReadOnlyList<T>>(result);
        try
        {
            var node = JsonNode.Parse(response.Body);
            if (node is not JsonObject) return new DesktopWorkResult<IReadOnlyList<T>>.MalformedResponse();
            var next = Text(node!, "nextCursor");
            if (string.IsNullOrWhiteSpace(next)) next = null;
            if (next is not null && next == cursor || Bool(node!, "hasMore") == true && next is null)
                return new DesktopWorkResult<IReadOnlyList<T>>.MalformedResponse();
            var items = node?["items"]?.AsArray();
            if (items is null || items.Count > 500) return new DesktopWorkResult<IReadOnlyList<T>>.MalformedResponse();
            var mapped = items.Select(item => item is null ? null : map(item)).ToArray();
            return mapped.Any(item => item is null)
                ? new DesktopWorkResult<IReadOnlyList<T>>.MalformedResponse()
                : new DesktopWorkResult<IReadOnlyList<T>>.Succeeded(mapped!) { NextCursor = next };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return new DesktopWorkResult<IReadOnlyList<T>>.MalformedResponse(); }
    }

    private async System.Threading.Tasks.Task<DesktopWorkResult<T>> SendEntityAsync<T>(string path, HttpMethod method, JsonObject body, Func<JsonNode, T?> map, long? version, string? key, CancellationToken cancellationToken, bool catalog = false) where T : class
    {
        var result = await SendAsync(path, method, body, version, key, cancellationToken).ConfigureAwait(false);
        if (result is not AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.OK or HttpStatusCode.Created } response) return catalog ? CatalogFailure<T>(result) : Failure<T>(result);
        try { return JsonNode.Parse(response.Body) is { } node && map(node) is { } entity ? new DesktopWorkResult<T>.Succeeded(entity, ReadVersion(response.EntityTag)) : new DesktopWorkResult<T>.MalformedResponse(); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return new DesktopWorkResult<T>.MalformedResponse(); }
    }

    private async System.Threading.Tasks.Task<DesktopWorkResult<bool>> SendBooleanAsync(string path, JsonObject body, long? version, string? key, CancellationToken cancellationToken)
    {
        var result = await SendAsync(path, HttpMethod.Post, body, version, key, cancellationToken).ConfigureAwait(false);
        return result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.OK or HttpStatusCode.NoContent }
            ? new DesktopWorkResult<bool>.Succeeded(true) : Failure<bool>(result);
    }

    private System.Threading.Tasks.Task<AuthenticatedGetResult> SendAsync(string path, HttpMethod method, JsonObject body, long? version, string? key, CancellationToken cancellationToken) =>
        _executor.SendAsync(method, Uri(path), JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions), Correlation(), version is null ? null : $"\"v{version}\"", key, cancellationToken);
    private Uri Uri(string path) => new(_root + path, UriKind.Absolute);
    private static string Correlation() => Guid.NewGuid().ToString("D");
    private static string Key() => Guid.NewGuid().ToString("D");
    private static JsonNode? NullIfWhiteSpace(string? value) => string.IsNullOrWhiteSpace(value) ? null : JsonValue.Create(value.Trim());

    private static DesktopWorkResult<T> Failure<T>(AuthenticatedGetResult result)
    {
        if (result is AuthenticatedGetResult.AuthenticationFailure) return new DesktopWorkResult<T>.AuthenticationFailure();
        if (result is AuthenticatedGetResult.ServerUnavailable || result is AuthenticatedGetResult.Response { StatusCode: >= HttpStatusCode.InternalServerError }) return new DesktopWorkResult<T>.ServerUnavailable();
        if (result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.Forbidden }) return new DesktopWorkResult<T>.Forbidden();
        if (result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.NotFound }) return new DesktopWorkResult<T>.NotFound();
        if (result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.Conflict } conflict && ErrorCode(conflict.Body) == "CATALOG_CYCLE")
            return new DesktopWorkResult<T>.ValidationFailure("Нельзя переместить папку внутрь неё самой или её вложенной папки.");
        if (result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity } response) return new DesktopWorkResult<T>.ValidationFailure(Problem(response.Body));
        if (result is AuthenticatedGetResult.Response { StatusCode: HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed }) return new DesktopWorkResult<T>.Conflict();
        return new DesktopWorkResult<T>.MalformedResponse();
    }

    private static string? ErrorCode(string body) { try { return JsonNode.Parse(body)?["code"]?.GetValue<string>(); } catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; } }
    private static string Problem(string body) { try { return JsonNode.Parse(body)?["title"]?.GetValue<string>() ?? "Проверьте данные."; } catch { return "Проверьте данные."; } }
    private static long? ReadVersion(string? tag) => tag is { Length: >= 4 } && tag.StartsWith("\"v", StringComparison.Ordinal) && tag.EndsWith('"') && long.TryParse(tag.AsSpan(2, tag.Length - 3), out var value) ? value : null;
    private static string? Text(JsonNode n, string name) => n[name]?.GetValue<string>();
    private static DesktopCatalogItem? MapCatalog(JsonNode n) => Guid.TryParse(Text(n, "id"), out var id) && n["version"]?.GetValue<long>() is > 0 and var version && Text(n, "name") is { Length: > 0 } name && Text(n, "itemType") is { Length: > 0 } type
        ? new(id, version, name, type, Text(n, "description"), Text(n, "fileExtension"), Text(n, "lifecycleState") ?? "active", n["parentItemId"] is null ? null : Guid.Parse(Text(n, "parentItemId")!)) { WebUrl = Text(n, "webUrl") } : null;
    private static DesktopContact? MapContact(JsonNode n) => Guid.TryParse(Text(n, "id"), out var id) && n["version"]?.GetValue<long>() is > 0 and var version && Text(n, "displayName") is { Length: > 0 } display && Text(n, "firstName") is { Length: > 0 } first
        ? new(id, version, display, first, Text(n, "lastName"), Text(n, "notes"), Text(n, "status") ?? "active", Text(n, "lifecycleState") ?? "active")
        { Profile = n["profile"] is { } profile ? Task.Application.ProductData.CounterpartyProfile.Parse(profile.ToJsonString()) : new() } : null;
    private static DesktopSearchResult? MapSearch(JsonNode n) => Guid.TryParse(Text(n, "objectId"), out var id) && Text(n, "objectType") is { Length: > 0 } type && Text(n, "title") is { Length: > 0 } title && n["version"]?.GetValue<long>() is > 0 and var version && DateTimeOffset.TryParse(Text(n, "updatedAt"), out var updated)
        ? new(id, type, title, Guid.TryParse(Text(n, "parentObjectId"), out var parent) ? parent : null, version, updated, Text(n, "description")) : null;
    private static DesktopNotification? MapNotification(JsonNode n) => Guid.TryParse(Text(n, "id"), out var id) && n["version"]?.GetValue<long>() is > 0 and var version && Text(n, "notificationType") is { Length: > 0 } notificationType && Text(n, "title") is { Length: > 0 } title && Text(n, "body") is { } body && DateTimeOffset.TryParse(Text(n, "notBefore"), out var at)
        ? new(id, version, notificationType, title, body, Text(n, "severity") ?? "info", Text(n, "status") ?? "pending", Guid.TryParse(Text(n, "sourceObjectId"), out var source) ? source : null, at, DateEither(n, "expiresAt", "expires_at"), n["actionPayload"] is { } payload ? Text(payload, "sourceObjectType") : null, n["actionPayload"] is { } actions && Guid.TryParse(Text(actions, "reminderId"), out var reminder) ? reminder : null, DateEither(n, "deliveredAt", "delivered_at")) : null;
    private static DesktopFileLocation? MapLocation(JsonNode n) => Guid.TryParse(Text(n, "id"), out var id) && n["version"]?.GetValue<long>() is > 0 and var version && Text(n, "locationType") is { Length: > 0 } type && Text(n, "rawPath") is { Length: > 0 } path && n["canOpenOnDevice"] is JsonValue flag && flag.TryGetValue<bool>(out var canOpen)
        ? new(id, version, type, path, canOpen, Bool(n, "isPrimary") ?? false,
            Bool(n, "isEnabled") ?? true, Int(n, "priority") ?? 0) : null;
    private static DesktopLifecycleItem? MapLifecycle(JsonNode n) => Guid.TryParse(Text(n, "objectId"), out var id) && Text(n, "objectType") is { Length: > 0 } type && Text(n, "title") is { Length: > 0 } title && n["version"]?.GetValue<long>() is > 0 and var version && Text(n, "lifecycleState") is { Length: > 0 } lifecycle && DateTimeOffset.TryParse(Text(n, "updatedAt"), out var updated)
        ? new(id, type, title, version, lifecycle, updated,
            DateEither(n, "archivedAt", "archived_at"), DateEither(n, "deletedAt", "deleted_at"),
            DateEither(n, "purgeAfter", "purge_after"), Text(n, "status") ?? string.Empty) : null;
    private static DesktopUserSettings? MapUserSettings(JsonNode n) =>
        n["version"]?.GetValue<long>() is > 0 and var version && Text(n, "language") is { Length: > 0 } language && Text(n, "timeFormat") is { Length: > 0 } format && Text(n, "workdayStart") is { Length: > 0 } start && Text(n, "workdayEnd") is { Length: > 0 } end && Text(n, "missingFileBehavior") is { Length: > 0 } missing && Int(n, "firstDayOfWeek") is { } first && Int(n, "defaultTaskDurationMinutes") is { } duration && Int(n, "defaultReminderOffsetMinutes") is { } reminder && Bool(n, "autostartEnabled") is { } autostart && Bool(n, "allowLocalPaths") is { } local && Bool(n, "confirmCatalogDelete") is { } confirm && ReadIntArray(n, "weekendDays") is { } weekends
            ? new(version, language, format, first, start, end, weekends, duration, reminder, autostart, local, confirm, missing, Text(n, "dateOnlyReminderTime") ?? "09:00:00", Text(n, "timeZone")) : null;
    private static DesktopNotificationPreferences? MapNotificationPreferences(JsonNode n) =>
        n["version"]?.GetValue<long>() is > 0 and var version && Bool(n, "enabled") is { } enabled && Bool(n, "desktopEnabled") is { } desktop && Bool(n, "soundEnabled") is { } sound && Int(n, "defaultSnoozeMinutes") is { } snooze
            ? new(version, enabled, desktop, sound, snooze, Text(n, "quietHoursStart"), Text(n, "quietHoursEnd"), Text(n, "quietHoursTimeZone")) : null;
    private static DesktopOrganizationSettings? MapOrganizationSettings(JsonNode n) =>
        n["version"]?.GetValue<long>() is > 0 and var version && Int(n, "trashRetentionDays") is { } trash && Int(n, "historyRetentionDays") is { } history && Int(n, "changeFeedRetentionDays") is { } changes && Int(n, "recurrenceHorizonDays") is { } horizon && Int(n, "recurrenceMinInstances") is { } instances && Text(n, "defaultWorkdayStart") is { Length: > 0 } start && Text(n, "defaultWorkdayEnd") is { Length: > 0 } end && Int(n, "firstDayOfWeek") is { } first && Int(n, "maxRequestBytes") is { } maximum
            ? new(version, trash, history, changes, horizon, instances, start, end, first, maximum) : null;
    private static int? Int(JsonNode n, string name) => n[name] is JsonValue value && value.TryGetValue<int>(out var result) ? result : null;
    private static bool? Bool(JsonNode n, string name) => n[name] is JsonValue value && value.TryGetValue<bool>(out var result) ? result : null;
    private static DateTimeOffset? Date(JsonNode n, string name) => DateTimeOffset.TryParse(Text(n, name), out var result) ? result : null;
    private static DateTimeOffset? DateEither(JsonNode n, string camelName, string databaseName) =>
        Date(n, camelName) ?? Date(n, databaseName);
    private static IReadOnlyList<int>? ReadIntArray(JsonNode n, string name)
    {
        if (n[name] is not JsonArray values) return null;
        var result = new List<int>(values.Count);
        foreach (var value in values)
            if (value is JsonValue item && item.TryGetValue<int>(out var parsed)) result.Add(parsed); else return null;
        return result;
    }
}
