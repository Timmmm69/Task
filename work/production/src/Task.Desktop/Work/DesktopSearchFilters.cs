using System.Globalization;

namespace Task.Desktop.Work;

public enum DesktopSearchType
{
    Task, CalendarEvent, Project, CatalogItem, FileLocation, Contact, Company,
    Interaction, Comment, EmployeeProfile
}

// Cross-type search states, not task statuses or archive/trash states.
public enum DesktopSearchLifecycle { Active, Completed }

/// <summary>Immutable filters for GET /search. Collection inputs are copied.</summary>
public sealed class DesktopSearchFilters
{
    public static DesktopSearchFilters Empty { get; } = new();

    public DesktopSearchFilters(IEnumerable<DesktopSearchType>? types = null,
        IEnumerable<Guid>? projectIds = null, IEnumerable<Guid>? userIds = null,
        IEnumerable<Guid>? departments = null, IEnumerable<Guid>? contactIds = null,
        bool? hasFiles = null, IEnumerable<DesktopSearchLifecycle>? lifecycle = null,
        DateTimeOffset? from = null, DateTimeOffset? to = null, int? limit = null)
    {
        Types = Copy(types); ProjectIds = Copy(projectIds); UserIds = Copy(userIds);
        Departments = Copy(departments); ContactIds = Copy(contactIds); Lifecycle = Copy(lifecycle);
        HasFiles = hasFiles; From = from?.ToUniversalTime(); To = to?.ToUniversalTime(); Limit = limit;
    }

    public IReadOnlyList<DesktopSearchType> Types { get; }
    public IReadOnlyList<Guid> ProjectIds { get; }
    public IReadOnlyList<Guid> UserIds { get; }
    public IReadOnlyList<Guid> Departments { get; }
    public IReadOnlyList<Guid> ContactIds { get; }
    public bool? HasFiles { get; }
    public IReadOnlyList<DesktopSearchLifecycle> Lifecycle { get; }
    public DateTimeOffset? From { get; }
    public DateTimeOffset? To { get; }
    public int? Limit { get; }

    internal string? Serialize(out string parameters)
    {
        parameters = "";
        if (Types.Any(type => !Enum.IsDefined(type)) || Lifecycle.Any(state => !Enum.IsDefined(state)))
            return "Неизвестный тип объекта или состояние поиска.";
        if (new[] { ProjectIds, UserIds, Departments, ContactIds }.Any(ids => ids.Count > 100 || ids.Contains(Guid.Empty)))
            return "Укажите не более 100 непустых идентификаторов в каждом фильтре.";
        if (Limit is < 1 or > 500) return "Размер страницы должен быть от 1 до 500.";
        if (From > To) return "Начало периода не может быть позже окончания.";
        if (HasFiles is not null && Types.Count > 0 && !Types.Any(type => type is
            DesktopSearchType.Task or DesktopSearchType.Project or DesktopSearchType.CatalogItem or
            DesktopSearchType.Contact or DesktopSearchType.Company or DesktopSearchType.FileLocation))
            return "Фильтр файлов несовместим с выбранными типами объектов.";

        var parts = new List<string>();
        AddList("types", Types.Select(type => type switch
        {
            DesktopSearchType.CalendarEvent => "calendar_event",
            DesktopSearchType.CatalogItem => "catalog_item",
            DesktopSearchType.FileLocation => "file_location",
            DesktopSearchType.EmployeeProfile => "employee_profile",
            _ => type.ToString().ToLowerInvariant()
        }));
        AddList("projectIds", ProjectIds.Select(id => id.ToString("D")));
        AddList("userIds", UserIds.Select(id => id.ToString("D")));
        AddList("departments", Departments.Select(id => id.ToString("D")));
        AddList("contactIds", ContactIds.Select(id => id.ToString("D")));
        AddList("lifecycle", Lifecycle.Select(state => state.ToString().ToLowerInvariant()));
        if (HasFiles is { } files) Add("hasFiles", files ? "true" : "false");
        if (From is { } start) Add("from", start.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        if (To is { } end) Add("to", end.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        if (Limit is { } limit) Add("limit", limit.ToString(CultureInfo.InvariantCulture));
        parameters = string.Join('&', parts);
        return null;

        void Add(string name, string value) => parts.Add(name + "=" + Uri.EscapeDataString(value));
        void AddList(string name, IEnumerable<string> values)
        {
            var list = string.Join(',', values.Order(StringComparer.Ordinal));
            if (list.Length > 0) Add(name, list);
        }
    }

    private static IReadOnlyList<T> Copy<T>(IEnumerable<T>? values) =>
        Array.AsReadOnly(values?.Distinct().ToArray() ?? []);
}
