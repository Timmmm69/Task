using System.IO;
using Task.Desktop.TaskApi;
using Task.Desktop.ViewModels;
using Task.Desktop.Work;

namespace Task.Desktop.Tests.Work;

public interface IDocumentPathClient : IDesktopWorkApiClient, IDesktopFileLocationsClient, IDesktopObjectLinksClient { }

public class DocumentPathClientProxy : PathClientProxy
{
    public new static (IDocumentPathClient Client, DocumentPathClientProxy State) Make()
    {
        var client = Create<IDocumentPathClient, DocumentPathClientProxy>();
        return (client, (DocumentPathClientProxy)(object)client);
    }
}

public sealed class TaskDocumentAttachmentBatchTests
{
    [Fact]
    public async System.Threading.Tasks.Task MixedBatch_ReportsDuplicateMissingAndLaterSuccess()
    {
        var root = Path.Combine(Path.GetTempPath(), "TaskAttachmentBatch", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var first = Path.Combine(root, "first.txt");
            var afterFailure = Path.Combine(root, "after.txt");
            var missing = Path.Combine(root, "missing.txt");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(afterFailure, "after");
            var (client, state) = DocumentPathClientProxy.Make();
            var links = new List<Guid>();
            TaskDocumentsViewModel? documents = null;
            documents = new(Guid.NewGuid(), new TaskDocumentAccess(client, client), (_, _) =>
                System.Threading.Tasks.Task.FromResult<IReadOnlyList<TaskChoice>?>([]), async (id, attach, _) =>
            {
                if (attach) links.Add(id); else links.Remove(id);
                documents!.SetSnapshot(links.Select(target =>
                {
                    var item = state.Items.Single(candidate => candidate.Id == target);
                    return new TaskDocument(Guid.NewGuid(), target, item.Name, item.ItemType);
                }).ToArray());
                await System.Threading.Tasks.Task.CompletedTask;
                return true;
            }, _ => true, () => true, () => true);
            documents.SetSnapshot([]);

            Assert.True(await documents.AttachPathsCommand.ExecuteAsync(new[] { first, first, missing, afterFailure }));
            Assert.Equal("Прикреплено: 2. Уже в задаче: 1. Не прикреплено: 1.", documents.Message.Split('\n')[0]);
            Assert.Equal(2, documents.Items.Count);
            Assert.Equal(new[] { "first.txt", "after.txt" }.Order(), documents.Items.Select(item => item.Name).Order());
            Assert.Equal("first", await File.ReadAllTextAsync(first));
            Assert.Equal("after", await File.ReadAllTextAsync(afterFailure));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async System.Threading.Tasks.Task CorporateStyleBatch_StopsFurtherLinksWhenAccessChangesAfterVersionedWrite()
    {
        var root = Path.Combine(Path.GetTempPath(), "TaskAttachmentAccess", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var first = Path.Combine(root, "first.txt");
            var second = Path.Combine(root, "second.txt");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(second, "second");
            var (client, state) = DocumentPathClientProxy.Make();
            var access = true;
            var version = 1L;
            var writes = 0;
            TaskDocumentsViewModel? documents = null;
            documents = new(Guid.NewGuid(), new TaskDocumentAccess(client, client), (_, _) =>
                System.Threading.Tasks.Task.FromResult<IReadOnlyList<TaskChoice>?>([]), async (id, attach, _) =>
            {
                Assert.True(attach);
                Assert.True(access);
                writes++;
                version++;
                documents!.SetSnapshot([new TaskDocument(Guid.NewGuid(), id,
                    state.Items.Single(item => item.Id == id).Name, "file_reference")]);
                access = false;
                await System.Threading.Tasks.Task.CompletedTask;
                return true;
            }, _ => access, () => access, () => true);
            documents.SetSnapshot([]);

            Assert.True(await documents.AttachPathsCommand.ExecuteAsync(new[] { first, second }));
            Assert.Equal(2, version);
            Assert.Equal(1, writes);
            Assert.Single(documents.Items);
            Assert.Equal("Прикреплено: 1. Уже в задаче: 0. Не прикреплено: 1.", documents.Message.Split('\n')[0]);
            Assert.Contains("Для привязки нужны права и подключение.", documents.Message);
        }
        finally { Directory.Delete(root, true); }
    }
}
