using System.Text.Json.Nodes;
using System.Net.Http;

namespace Task.Desktop.Work;

internal interface IProjectCatalog
{
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> CreateWebsiteAsync(Uri address, CancellationToken token);
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> RenameAsync(Guid id, long version, string name, CancellationToken token);
}

internal static class ProjectWebLink
{
    public static Uri? Parse(string? value) =>
        value is { Length: > 0 and <= 2048 } && !value.Any(char.IsControl) &&
        Uri.TryCreate(value, UriKind.Absolute, out var address) && address.Scheme is "https" or "http" &&
        address.UserInfo.Length == 0 && address.Host.Length > 0 && address.IsWellFormedOriginalString()
            ? address : null;
}

public sealed partial class DesktopWorkApiClient : IProjectCatalog
{
    System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> IProjectCatalog.CreateWebsiteAsync(Uri address, CancellationToken token) =>
        SendEntityAsync("catalog-items", HttpMethod.Post, new JsonObject
        {
            ["itemType"] = "web_link",
            ["name"] = address.Host,
            ["webUrl"] = address.AbsoluteUri,
            ["sortOrder"] = 0
        }, MapCatalog, null, Key(), token, catalog: true);

    System.Threading.Tasks.Task<DesktopWorkResult<DesktopCatalogItem>> IProjectCatalog.RenameAsync(Guid id, long version, string name, CancellationToken token) =>
        SendEntityAsync($"catalog-items/{id:D}", HttpMethod.Patch, new JsonObject { ["name"] = name },
            MapCatalog, version, Key(), token, catalog: true);
}
