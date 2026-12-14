using System.Net;
using System.Text.Json.Nodes;
using Task.Desktop.Tests.Projects;
using Task.Desktop.ViewModels;
using Task.Desktop.Work;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.Tests.Work;

public sealed partial class DesktopWorkApiClientTests
{
    [Fact]
    public async AsyncTask ProjectFiles_ResolveKeepsPrimaryAndPriorityForRelocation()
    {
        var location = new JsonObject
        {
            ["id"] = Guid.NewGuid(),
            ["version"] = 2,
            ["locationType"] = "local_path",
            ["rawPath"] = @"C:\Docs\file.pdf",
            ["canOpenOnDevice"] = true,
            ["isPrimary"] = true,
            ["isEnabled"] = true,
            ["priority"] = 12
        };
        await using var fixture = await Fixture.CreateAsync((_, _) =>
            AsyncTask.FromResult(Json(HttpStatusCode.OK, new JsonObject { ["location"] = location }.ToJsonString())));
        var result = Assert.IsType<DesktopWorkResult<DesktopFileLocation?>.Succeeded>(
            await fixture.Client.ResolveLocationAsync(Guid.NewGuid()));
        Assert.True(result.Value!.IsPrimary);
        Assert.Equal(12, result.Value.Priority);
    }

    [Fact]
    public async AsyncTask ProjectFiles_WebLinkUsesProjectVersionAndRequiresWriteAccess()
    {
        const string address = "https://example.org/project";
        var project = ProjectFilesTests.Project();
        var target = Guid.NewGuid();
        var link = Guid.NewGuid();
        var linked = false;
        var website = new JsonObject
        {
            ["id"] = target,
            ["name"] = "example.org",
            ["itemType"] = "web_link",
            ["webUrl"] = address,
            ["version"] = 1,
            ["lifecycleState"] = "active"
        };
        await using var fixture = await Fixture.CreateAsync(async (request, token) =>
        {
            var route = request.RequestUri!.AbsolutePath;
            if (route.EndsWith("/links"))
            {
                if (request.Method == System.Net.Http.HttpMethod.Post)
                {
                    Assert.Equal("\"v5\"", request.Headers.IfMatch.Single().Tag);
                    var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
                    Assert.Equal("project_file", body["linkType"]!.ToString());
                    Assert.Equal(project.Id, body["sourceObjectId"]!.GetValue<Guid>());
                    Assert.Equal(target, body["targetObjectId"]!.GetValue<Guid>());
                    linked = true;
                    return Json(HttpStatusCode.Created, "{}");
                }
                var rows = new JsonArray();
                if (linked) rows.Add(new JsonObject
                {
                    ["id"] = link,
                    ["sourceObjectId"] = project.Id,
                    ["targetObjectId"] = target,
                    ["linkType"] = "project_file"
                });
                var response = Json(HttpStatusCode.OK, new JsonObject { ["items"] = rows, ["hasMore"] = false }.ToJsonString());
                response.Headers.ETag = new(linked ? "\"v6\"" : "\"v5\"");
                return response;
            }
            if (route.EndsWith("/catalog/tree")) return Json(HttpStatusCode.OK, """{"items":[],"hasMore":false}""");
            if (route.EndsWith("/catalog-items"))
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
                Assert.Equal("web_link", body["itemType"]!.ToString());
                Assert.Equal(address, body["webUrl"]!.ToString());
                return Json(HttpStatusCode.Created, website.ToJsonString());
            }
            Assert.EndsWith("/catalog-items/" + target, route);
            return Json(HttpStatusCode.OK, website.ToJsonString());
        });
        using var vm = new ProjectFilesViewModel(fixture.Client, fixture.Client,
            new(fixture.Client, ProjectFilesTests.Caps), fixture.Client.ResolveLocationAsync);
        vm.SetContext(project, ProjectFilesTests.Caps, true, true, true);
        await vm.RefreshCommand.ExecuteAsync();
        Assert.False(vm.CanEnter);
        vm.SetContext(project, [.. ProjectFilesTests.Caps, "FileCatalog.Create"], true, true, true);
        await vm.RefreshCommand.ExecuteAsync();
        Assert.True(vm.CanEnter);
        Assert.False(vm.CanAttachPaths);
        vm.BeginInput();
        vm.Input = address;
        await vm.SubmitCommand.ExecuteAsync();
        Assert.True(linked, vm.Message);
        Assert.Equal(address, Assert.Single(vm.Items).Website);
        Assert.True(vm.OpenCommand.CanExecute(null));
        vm.SetContext(project, [], false, false, false);
        Assert.False(vm.CopyCommand.CanExecute(null));
        Assert.Empty(vm.Items);
    }

    [Fact]
    public async AsyncTask ProjectFilesSectionConsumesAllLinkPagesAndResolvesNamesThroughCatalogGet()
    {
        var project = ProjectFilesTests.Project(); var pages = 0; var catalogReads = 0;
        await using var fixture = await Fixture.CreateAsync((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/links"))
            {
                pages++;
                if (pages == 2) Assert.Contains("cursor=next", request.RequestUri.Query);
                var rows = Enumerable.Range(0, pages == 1 ? 200 : 1).Select(_ => (JsonNode)new JsonObject
                {
                    ["id"] = Guid.NewGuid(),
                    ["sourceObjectId"] = project.Id,
                    ["targetObjectId"] = Guid.NewGuid(),
                    ["linkType"] = "project_file"
                }).ToArray();
                var response = Json(HttpStatusCode.OK, new JsonObject { ["items"] = new JsonArray(rows), ["hasMore"] = pages == 1, ["nextCursor"] = pages == 1 ? "next" : null }.ToJsonString());
                response.Headers.ETag = new("\"v7\""); return AsyncTask.FromResult(response);
            }
            Assert.Contains("/catalog-items/", request.RequestUri.AbsolutePath); catalogReads++;
            var id = Guid.Parse(request.RequestUri.Segments[^1]);
            return AsyncTask.FromResult(Json(HttpStatusCode.OK, $$"""{"id":"{{id}}","version":1,"name":"Catalog {{catalogReads}}","itemType":"file_reference","lifecycleState":"active"}"""));
        });
        using var vm = new ProjectFilesViewModel(fixture.Client, fixture.Client, new(fixture.Client, ProjectFilesTests.Caps), fixture.Client.ResolveLocationAsync);
        vm.SetContext(project, ProjectFilesTests.Caps, true, true, true);
        await vm.RefreshCommand.ExecuteAsync();
        Assert.Equal(2, pages); Assert.Equal(201, catalogReads); Assert.Equal(201, vm.Items.Count);
        Assert.All(vm.Items, row => Assert.StartsWith("Catalog ", row.Title));
        Assert.Equal(ProjectSectionState.Loaded, vm.Section.State);
    }
}
