using System.Net.Http;
using System.Text.Json.Nodes;
using Task.Desktop.TaskApi;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Tests;

public sealed class SubtaskQuickDeleteTests
{
    [Fact]
    public async System.Threading.Tasks.Task ParentWorkspace_DeletesOnlyTerminalChild_ReloadsAndUndoRestores()
    {
        var client = new ParentWorkspaceClient();
        using var tasks = new TasksViewModel(client, ["Task.Read", "Task.Update"]);
        await tasks.ActivateAsync();
        await tasks.OpenByIdAsync(client.Parent.Id);
        await WaitForAsync(() => tasks.Workspace is { IsBusy: false, Subtasks.Count: 2 });
        var workspace = Assert.IsType<TaskWorkspaceViewModel>(tasks.Workspace);
        var completed = Assert.Single(workspace.Subtasks, item => item.Id == client.Completed.Id);
        var active = Assert.Single(workspace.Subtasks, item => item.Id == client.Active.Id);

        Assert.Equal(client.Completed.Version, completed.TrashableTaskVersion);
        Assert.Null(active.TrashableTaskVersion);
        Assert.Null(await tasks.TrashSubtaskAsync(active));
        Assert.Equal(0, client.TrashCalls);

        var receipt = await tasks.TrashSubtaskAsync(completed);
        Assert.Equal(client.Completed.Version + 1, receipt);
        Assert.Equal(1, client.TrashCalls);
        Assert.Equal((client.Completed.Id, client.Completed.Version), client.LastTrash);
        Assert.Same(workspace, tasks.Workspace);
        Assert.DoesNotContain(tasks.Workspace!.Subtasks, item => item.Id == client.Completed.Id);
        Assert.Contains(tasks.Workspace.Subtasks, item => item.Id == client.Active.Id);

        Assert.True(await tasks.RestoreTrashedTaskAsync(client.Completed.Id, receipt!.Value));
        await tasks.Workspace!.LoadAsync(); // mirrors the notice's Undo continuation after navigation.
        var restored = Assert.Single(tasks.Workspace.Subtasks, item => item.Id == client.Completed.Id);
        Assert.Equal(receipt.Value + 1, restored.TrashableTaskVersion);
        Assert.Equal((client.Completed.Id, receipt.Value), client.LastRestore);

        tasks.UpdateCapabilities(["Task.Read"]);
        Assert.Null(await tasks.TrashSubtaskAsync(restored));
        Assert.Equal(1, client.TrashCalls);
    }

    private static async System.Threading.Tasks.Task WaitForAsync(Func<bool> condition)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition()) await System.Threading.Tasks.Task.Delay(10, cancellation.Token);
    }

    private sealed class ParentWorkspaceClient : IDesktopTasksApiClient, IDesktopTaskWorkspaceClient
    {
        private bool _childTrashed;
        private long _childVersion = 7;
        public DesktopTaskDto Parent { get; } = Create("Parent", DesktopTaskStatus.InProgress, null, 4);
        public DesktopTaskDto Completed { get; } = Create("Completed child", DesktopTaskStatus.Completed, null, 7);
        public DesktopTaskDto Active { get; } = Create("Active child", DesktopTaskStatus.InProgress, null, 5);
        public int TrashCalls { get; private set; }
        public (Guid Id, long Version)? LastTrash { get; private set; }
        public (Guid Id, long Version)? LastRestore { get; private set; }

        public System.Threading.Tasks.Task<DesktopTasksApiResult<DesktopTaskPage>> GetTasksAsync(string? cursor = null, CancellationToken cancellationToken = default) =>
            System.Threading.Tasks.Task.FromResult<DesktopTasksApiResult<DesktopTaskPage>>(new DesktopTasksApiResult<DesktopTaskPage>.Succeeded(new([Parent], null, 1)));
        public System.Threading.Tasks.Task<DesktopTasksApiResult<DesktopTaskDto>> GetTaskByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            System.Threading.Tasks.Task.FromResult<DesktopTasksApiResult<DesktopTaskDto>>(new DesktopTasksApiResult<DesktopTaskDto>.Succeeded(id == Parent.Id ? Parent : CurrentCompleted()));
        public System.Threading.Tasks.Task<DesktopTaskWriteResult<DesktopTaskDto>> CreateTaskAsync(DesktopCreateTaskCommand command, CancellationToken cancellationToken = default) =>
            System.Threading.Tasks.Task.FromResult<DesktopTaskWriteResult<DesktopTaskDto>>(new DesktopTaskWriteResult<DesktopTaskDto>.Forbidden());
        public System.Threading.Tasks.Task<DesktopTaskWriteResult<DesktopTaskDto>> PatchTaskAsync(DesktopPatchTaskCommand command, CancellationToken cancellationToken = default) =>
            System.Threading.Tasks.Task.FromResult<DesktopTaskWriteResult<DesktopTaskDto>>(new DesktopTaskWriteResult<DesktopTaskDto>.Forbidden());
        public System.Threading.Tasks.Task<DesktopTaskWriteResult<DesktopTaskDto>> TransitionTaskAsync(DesktopTransitionTaskCommand command, CancellationToken cancellationToken = default) =>
            System.Threading.Tasks.Task.FromResult<DesktopTaskWriteResult<DesktopTaskDto>>(new DesktopTaskWriteResult<DesktopTaskDto>.Forbidden());
        public System.Threading.Tasks.Task<DesktopTaskWriteResult<DesktopTaskDto>> TrashTaskAsync(Guid id, long expectedVersion, CancellationToken cancellationToken = default)
        {
            TrashCalls++; LastTrash = (id, expectedVersion);
            if (id != Completed.Id || expectedVersion != _childVersion) return System.Threading.Tasks.Task.FromResult<DesktopTaskWriteResult<DesktopTaskDto>>(new DesktopTaskWriteResult<DesktopTaskDto>.VersionConflict());
            _childTrashed = true; _childVersion++;
            return System.Threading.Tasks.Task.FromResult<DesktopTaskWriteResult<DesktopTaskDto>>(new DesktopTaskWriteResult<DesktopTaskDto>.Succeeded(CurrentCompleted(), _childVersion, false));
        }
        public System.Threading.Tasks.Task<DesktopTaskWriteResult<DesktopTaskDto>> RestoreTrashedTaskAsync(Guid id, long expectedVersion, CancellationToken cancellationToken = default)
        {
            LastRestore = (id, expectedVersion);
            if (id != Completed.Id || !_childTrashed || expectedVersion != _childVersion) return System.Threading.Tasks.Task.FromResult<DesktopTaskWriteResult<DesktopTaskDto>>(new DesktopTaskWriteResult<DesktopTaskDto>.VersionConflict());
            _childTrashed = false; _childVersion++;
            return System.Threading.Tasks.Task.FromResult<DesktopTaskWriteResult<DesktopTaskDto>>(new DesktopTaskWriteResult<DesktopTaskDto>.Succeeded(CurrentCompleted(), _childVersion, false));
        }
        public System.Threading.Tasks.Task<TaskWorkspaceResult> GetOptionsAsync(string query, CancellationToken token) =>
            System.Threading.Tasks.Task.FromResult(new TaskWorkspaceResult(new JsonObject(), Parent.Version, null));
        public System.Threading.Tasks.Task<TaskWorkspaceResult> GetWorkspaceAsync(Guid id, CancellationToken token)
        {
            var children = new JsonArray { Json(Active) };
            if (!_childTrashed) children.Add(Json(CurrentCompleted()));
            return System.Threading.Tasks.Task.FromResult(new TaskWorkspaceResult(new JsonObject
            {
                ["subtasks"] = children,
                ["checklist"] = new JsonArray(),
                ["comments"] = new JsonArray(),
                ["dependencies"] = new JsonArray(),
                ["history"] = new JsonArray(),
                ["historyVisible"] = true,
            }, Parent.Version, null));
        }
        public System.Threading.Tasks.Task<TaskWorkspaceResult> WriteWorkspaceAsync(Guid id, long version, string path, HttpMethod method, JsonObject body, string key, CancellationToken token) =>
            System.Threading.Tasks.Task.FromResult(new TaskWorkspaceResult(null, version, "Not used by subtask delete."));

        private DesktopTaskDto CurrentCompleted() => Completed with { Version = _childVersion };
        private static JsonObject Json(DesktopTaskDto task) => new()
        {
            ["id"] = task.Id.ToString("D"),
            ["name"] = task.Title,
            ["status"] = task.Status switch { DesktopTaskStatus.Completed => "completed", DesktopTaskStatus.Cancelled => "cancelled", DesktopTaskStatus.InProgress => "in_progress", _ => "new" },
            ["version"] = task.Version,
        };
        private static DesktopTaskDto Create(string title, DesktopTaskStatus status, Guid? parent, long version) => new(
            Guid.NewGuid(), Guid.NewGuid(), version, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, title, Guid.NewGuid(), status,
            DesktopTaskPriority.Normal, null, null, [], [], null, new global::Task.Domain.TaskCardContent { ParentTaskId = parent });
    }
}
