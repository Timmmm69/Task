using System.Net;
using System.Text.Json;
using Task.Domain;

namespace Task.ServiceHosts.Tests;

public sealed partial class TaskEndpointsTests
{
    [Fact]
    public async global::System.Threading.Tasks.Task TrashThenRestore_UsesVersionedLifecycleAndActorScopedRead()
    {
        var original = TaskInStatus(TaskWorkStatus.Cancelled);
        var reads = new FakeTaskReadStore(ToProjection(original));
        var aggregates = new FakeUpdateAggregateStore(original);
        using var server = CreateServer(reads, aggregateStore: aggregates);
        using var client = await CreateAuthenticatedClientAsync(server, OrganizationId);

        using var trash = new HttpRequestMessage(HttpMethod.Delete, TasksUrl + "/" + TaskId.ToString("D"));
        trash.Headers.TryAddWithoutValidation("If-Match", "\"v" + original.Metadata.Version + "\"");
        var deleted = await client.SendAsync(trash);

        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        Assert.Equal("\"v" + (original.Metadata.Version + 1) + "\"", deleted.Headers.ETag?.Tag);
        Assert.Equal(EntityLifecycleState.Trashed, aggregates.Task!.Metadata.LifecycleState);
        using var deletedBody = JsonDocument.Parse(await deleted.Content.ReadAsStringAsync());
        Assert.Equal(TaskId, deletedBody.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(original.Metadata.Version + 1, deletedBody.RootElement.GetProperty("version").GetInt64());

        using var restore = new HttpRequestMessage(HttpMethod.Post, TasksUrl + "/" + TaskId.ToString("D") + "/restore");
        restore.Headers.TryAddWithoutValidation("If-Match", "\"v" + aggregates.Task.Metadata.Version + "\"");
        var restored = await client.SendAsync(restore);

        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.True(reads.IncludingTrashedRequested);
        Assert.Equal(EntityLifecycleState.Active, aggregates.Task.Metadata.LifecycleState);
        Assert.Equal("\"v" + (original.Metadata.Version + 2) + "\"", restored.Headers.ETag?.Tag);
    }

    [Fact]
    public async global::System.Threading.Tasks.Task Trash_RejectsStaleVersionAndDeniedWriterWithoutChangingTask()
    {
        var original = TaskInStatus(TaskWorkStatus.Cancelled);
        var aggregates = new FakeUpdateAggregateStore(original);
        using (var staleServer = CreateServer(new FakeTaskReadStore(ToProjection(original)), aggregateStore: aggregates))
        using (var staleClient = await CreateAuthenticatedClientAsync(staleServer, OrganizationId))
        {
            using var stale = new HttpRequestMessage(HttpMethod.Delete, TasksUrl + "/" + TaskId.ToString("D"));
            stale.Headers.TryAddWithoutValidation("If-Match", "\"v" + (original.Metadata.Version - 1) + "\"");
            await AssertProblemAsync(await staleClient.SendAsync(stale), HttpStatusCode.PreconditionFailed, "VERSION_CONFLICT");
            Assert.Same(original, aggregates.Task);
        }

        using var deniedServer = CreateServer(new FakeTaskReadStore(ToProjection(original)),
            aggregateStore: new FakeUpdateAggregateStore(original), grantTaskWrite: false);
        using var deniedClient = await CreateAuthenticatedClientAsync(deniedServer, OrganizationId);
        using var denied = new HttpRequestMessage(HttpMethod.Delete, TasksUrl + "/" + TaskId.ToString("D"));
        denied.Headers.TryAddWithoutValidation("If-Match", "\"v" + original.Metadata.Version + "\"");
        Assert.Equal(HttpStatusCode.Forbidden, (await deniedClient.SendAsync(denied)).StatusCode);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async global::System.Threading.Tasks.Task Trash_HiddenOrReadOnlyTaskReturnsNotFoundBeforeLifecycleLoad(bool hidden, bool readOnly)
    {
        var original = TaskInStatus(TaskWorkStatus.Cancelled);
        var aggregates = new FakeUpdateAggregateStore(original);
        using var server = CreateServer(new FakeTaskReadStore(ToProjection(original)) { HideFromActor = hidden, DenyObjectWrite = readOnly },
            aggregateStore: aggregates);
        using var client = await CreateAuthenticatedClientAsync(server, OrganizationId);
        using var request = new HttpRequestMessage(HttpMethod.Delete, TasksUrl + "/" + TaskId.ToString("D"));
        request.Headers.TryAddWithoutValidation("If-Match", "\"v" + original.Metadata.Version + "\"");

        await AssertProblemAsync(await client.SendAsync(request), HttpStatusCode.NotFound, "OBJECT_NOT_VISIBLE");
        Assert.Same(original, aggregates.Task);
    }
}
