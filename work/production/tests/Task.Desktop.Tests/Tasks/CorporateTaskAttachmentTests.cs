using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;
using Task.Desktop.TaskApi;
using Task.Desktop.ViewModels;
using Task.Desktop.Work;
using Task.Desktop.Tests.Work;

namespace Task.Desktop.Tests.TaskScreen;

public sealed class CorporateAttachmentClient : IDesktopTasksApiClient, IDesktopTaskWorkspaceClient
{
    private readonly List<DesktopObjectLink> _links = [];
    private readonly Func<Guid, DesktopCatalogItem> _catalogItem;
    private DesktopTaskDto _task;
    public List<long> LinkVersions { get; } = [];

    public CorporateAttachmentClient(DesktopTaskDto task, Func<Guid, DesktopCatalogItem> catalogItem)
    {
        _task = task;
        _catalogItem = catalogItem;
    }

    public System.Threading.Tasks.Task<DesktopTasksApiResult<DesktopTaskPage>> GetTasksAsync(string? cursor = null, CancellationToken cancellationToken = default) =>
        Ready<DesktopTasksApiResult<DesktopTaskPage>>(new DesktopTasksApiResult<DesktopTaskPage>.Succeeded(new([_task], null, 1)));
    public System.Threading.Tasks.Task<DesktopTasksApiResult<DesktopTaskDto>> GetTaskByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Ready<DesktopTasksApiResult<DesktopTaskDto>>(new DesktopTasksApiResult<DesktopTaskDto>.Succeeded(_task));
    public System.Threading.Tasks.Task<DesktopTaskWriteResult<DesktopTaskDto>> CreateTaskAsync(DesktopCreateTaskCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<DesktopTaskWriteResult<DesktopTaskDto>> PatchTaskAsync(DesktopPatchTaskCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<DesktopTaskWriteResult<DesktopTaskDto>> TransitionTaskAsync(DesktopTransitionTaskCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<TaskWorkspaceResult> GetOptionsAsync(string query, CancellationToken token) => Ready(new TaskWorkspaceResult(new JsonObject(), _task.Version, null));
    public System.Threading.Tasks.Task<TaskWorkspaceResult> GetWorkspaceAsync(Guid id, CancellationToken token) => Ready(Workspace());
    public System.Threading.Tasks.Task<TaskWorkspaceResult> WriteWorkspaceAsync(Guid id, long version, string path, HttpMethod method, JsonObject body, string key, CancellationToken token) => WriteWorkspace(version, path, body);

    private System.Threading.Tasks.Task<TaskWorkspaceResult> WriteWorkspace(long version, string path, JsonObject body)
    {
        Assert.Equal(_task.Version, version);
        Assert.Equal("links", path);
        LinkVersions.Add(version);
        var target = body["targetObjectId"]!.GetValue<Guid>();
        _links.Add(new DesktopObjectLink(Guid.NewGuid(), _task.Id, target, "task_file"));
        _task = _task with { Version = version + 1, UpdatedAtUtc = DateTimeOffset.UtcNow };
        return Ready(Workspace());
    }

    private TaskWorkspaceResult Workspace()
    {
        var files = new JsonArray(_links.Select(link => (JsonNode)new JsonObject
        {
            ["id"] = link.Id.ToString("D"),
            ["targetId"] = link.TargetObjectId.ToString("D"),
            ["name"] = _catalogItem(link.TargetObjectId).Name,
            ["itemType"] = _catalogItem(link.TargetObjectId).ItemType
        }).ToArray());
        return new(new JsonObject { ["files"] = files }, _task.Version, null);
    }

    private static System.Threading.Tasks.Task<T> Ready<T>(T value) => System.Threading.Tasks.Task.FromResult(value);
}

public sealed class CorporateTaskAttachmentTests
{
    [Fact]
    public async System.Threading.Tasks.Task TwoAttachments_UseFreshVersionAndKeepWorkspaceSnapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), "TaskCorporateAttachments", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var first = Path.Combine(root, "first.txt");
            var second = Path.Combine(root, "second.txt");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(second, "second");
            var source = new DesktopTaskDto(Guid.NewGuid(), Guid.NewGuid(), 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
                "Corporate attachment", Guid.NewGuid(), DesktopTaskStatus.New, DesktopTaskPriority.Normal, null, null, [], [], null, new());
            var (documentClient, catalog) = DocumentPathClientProxy.Make();
            var client = new CorporateAttachmentClient(source, id => catalog.Items.Single(item => item.Id == id));
            using var tasks = new TasksViewModel(client, ["Task.Read", "Task.Update", "ObjectLink.Read", "ObjectLink.Create", "ObjectLink.Delete",
                "FileCatalog.Read", "FileCatalog.Create", "FileCatalog.Update", "FileLocation.Update", "FileReference.Open"]);
            typeof(TasksViewModel).GetField("_taskDocuments", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(tasks, new TaskDocumentAccess(documentClient, documentClient));

            await tasks.ActivateAsync();
            tasks.SelectedItem = Assert.Single(tasks.Items);
            await WaitForAsync(() => tasks.Workspace?.Documents?.CanAttachPaths == true);
            var documents = tasks.Workspace!.Documents!;

            Assert.True(await documents.AttachPathsCommand.ExecuteAsync(new[] { first, second }));
            Assert.Equal([1L, 2L], client.LinkVersions);
            Assert.Equal(3, tasks.SelectedDetails!.Source.Version);
            Assert.Same(documents, tasks.Workspace!.Documents);
            Assert.Equal(new[] { "first.txt", "second.txt" }, documents.Items.Select(item => item.Name).Order());
        }
        finally { Directory.Delete(root, true); }
    }

    private static async System.Threading.Tasks.Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await System.Threading.Tasks.Task.Delay(10, timeout.Token);
    }
}
