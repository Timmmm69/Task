using System.Net;
using System.Net.Http;
using System.Text.Json;
using Task.Desktop.ViewModels;
using Task.Desktop.Work;

namespace Task.Desktop.Tests.Work;

public sealed partial class DesktopWorkApiClientTests
{
    [Fact]
    public async System.Threading.Tasks.Task EmptyFiltersPreserveLegacySearchAndEncoding()
    {
        await using var fixture = await Fixture.CreateAsync((_, _) =>
            System.Threading.Tasks.Task.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        await fixture.Client.SearchAsync("  Поиск & +/?=  ");
        await fixture.Client.SearchAsync("  Поиск & +/?=  ", new(types: [], projectIds: [], lifecycle: []), null, default);
        Assert.Equal(fixture.Requests[0].Uri, fixture.Requests[1].Uri);
        Assert.Equal("?q=" + Uri.EscapeDataString("Поиск & +/?=") + "&limit=100", fixture.Requests[0].Uri.Query);
        Assert.All(fixture.Requests, r => { Assert.Equal(HttpMethod.Get, r.Method); Assert.Equal("AT_initial", r.Bearer); });
    }

    [Theory]
    [InlineData(DesktopSearchType.Task, "task")]
    [InlineData(DesktopSearchType.CalendarEvent, "calendar_event")]
    [InlineData(DesktopSearchType.Project, "project")]
    [InlineData(DesktopSearchType.CatalogItem, "catalog_item")]
    [InlineData(DesktopSearchType.FileLocation, "file_location")]
    [InlineData(DesktopSearchType.Contact, "contact")]
    [InlineData(DesktopSearchType.Company, "company")]
    [InlineData(DesktopSearchType.Interaction, "interaction")]
    [InlineData(DesktopSearchType.Comment, "comment")]
    [InlineData(DesktopSearchType.EmployeeProfile, "employee_profile")]
    public async System.Threading.Tasks.Task SearchTypeUsesServerToken(DesktopSearchType type, string token)
    {
        await using var fixture = await Fixture.CreateAsync((_, _) =>
            System.Threading.Tasks.Task.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        await fixture.Client.SearchAsync("alpha", new(types: [type]), null, default);
        Assert.Equal(token, SearchParameters(Assert.Single(fixture.Requests).Uri)["types"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async System.Threading.Tasks.Task CombinedFiltersAreCanonicalCopiedAndPreservedOnEveryPage(bool hasFiles)
    {
        var a = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var b = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var ids = new List<Guid> { b, a, b };
        var from = new DateTimeOffset(2026, 10, 16, 12, 0, 0, TimeSpan.FromHours(3));
        var filters = new DesktopSearchFilters(types: [DesktopSearchType.Project, DesktopSearchType.Task],
            projectIds: ids, userIds: ids, departments: ids, contactIds: ids, hasFiles: hasFiles,
            lifecycle: [DesktopSearchLifecycle.Completed, DesktopSearchLifecycle.Active, DesktopSearchLifecycle.Active],
            from: from, to: from.AddHours(2), limit: 17);
        ids.Clear();
        var calls = 0;
        await using var fixture = await Fixture.CreateAsync((_, _) => System.Threading.Tasks.Task.FromResult(
            Json(HttpStatusCode.OK, calls++ == 0 ? "{\"items\":[],\"nextCursor\":\"next+/=\"}" : "{\"items\":[]}")));
        var first = Assert.IsType<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.Succeeded>(
            await fixture.Client.SearchAsync("alpha & beta", filters, null, default));
        Assert.Single(fixture.Requests); // No automatic draining.
        Assert.Equal("next+/=", first.NextCursor);
        await fixture.Client.SearchAsync("alpha & beta", filters, first.NextCursor, default);
        var p = SearchParameters(fixture.Requests[0].Uri);
        Assert.Equal("project,task", p["types"]);
        foreach (var key in new[] { "projectIds", "userIds", "departments", "contactIds" }) Assert.Equal($"{a:D},{b:D}", p[key]);
        Assert.Equal("active,completed", p["lifecycle"]);
        Assert.Equal(hasFiles ? "true" : "false", p["hasFiles"]);
        Assert.Equal("2026-10-16T09:00:00.0000000Z", p["from"]);
        Assert.Equal("2026-10-16T11:00:00.0000000Z", p["to"]);
        Assert.Equal("17", p["limit"]);
        Assert.Equal(11, p.Count);
        var next = SearchParameters(fixture.Requests[1].Uri);
        Assert.Equal("next+/=", next["cursor"]); next.Remove("cursor");
        Assert.Equal(p.OrderBy(x => x.Key), next.OrderBy(x => x.Key));
    }

    public static IEnumerable<object[]> InvalidSearchFilters()
    {
        yield return [new DesktopSearchFilters(types: [(DesktopSearchType)99])];
        yield return [new DesktopSearchFilters(lifecycle: [(DesktopSearchLifecycle)99])];
        yield return [new DesktopSearchFilters(projectIds: [Guid.Empty])];
        yield return [new DesktopSearchFilters(userIds: [Guid.Empty])];
        yield return [new DesktopSearchFilters(departments: [Guid.Empty])];
        yield return [new DesktopSearchFilters(contactIds: [Guid.Empty])];
        yield return [new DesktopSearchFilters(projectIds: Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()))];
        yield return [new DesktopSearchFilters(userIds: Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()))];
        yield return [new DesktopSearchFilters(departments: Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()))];
        yield return [new DesktopSearchFilters(contactIds: Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()))];
        yield return [new DesktopSearchFilters(limit: 0)];
        yield return [new DesktopSearchFilters(limit: 501)];
        yield return [new DesktopSearchFilters(from: DateTimeOffset.UtcNow, to: DateTimeOffset.UtcNow.AddDays(-1))];
        yield return [new DesktopSearchFilters(types: [DesktopSearchType.CalendarEvent, DesktopSearchType.Interaction], hasFiles: true)];
        yield return [new DesktopSearchFilters(types: [DesktopSearchType.EmployeeProfile], hasFiles: false)];
    }

    [Theory]
    [MemberData(nameof(InvalidSearchFilters))]
    public async System.Threading.Tasks.Task InvalidFiltersAreRejectedWithoutHttp(DesktopSearchFilters filters)
    {
        await using var fixture = await Fixture.CreateAsync((_, _) => throw new InvalidOperationException("Unexpected HTTP"));
        Assert.IsType<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.ValidationFailure>(
            await fixture.Client.SearchAsync("alpha", filters, null, default));
        Assert.Empty(fixture.Requests);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(500)]
    public async System.Threading.Tasks.Task OpenAndEqualDateRangesAndLimitBoundsAreValid(int limit)
    {
        await using var fixture = await Fixture.CreateAsync((_, _) =>
            System.Threading.Tasks.Task.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        var date = DateTimeOffset.Parse("2026-10-16T00:00:00Z");
        foreach (var filters in new[] { new DesktopSearchFilters(from: date, limit: limit), new(to: date), new(from: date, to: date) })
            Assert.IsType<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.Succeeded>(await fixture.Client.SearchAsync("alpha", filters, null, default));
    }

    [Theory]
    [InlineData(401, "UNAUTHENTICATED", "AuthenticationFailure")]
    [InlineData(403, "FORBIDDEN", "Forbidden")]
    [InlineData(400, "VALIDATION_FAILED", "ValidationFailure")]
    [InlineData(422, "VALIDATION_FAILED", "ValidationFailure")]
    [InlineData(400, "SEARCH_CURSOR_INVALID", "Conflict")]
    [InlineData(410, "SEARCH_CURSOR_EXPIRED", "Conflict")]
    public async System.Threading.Tasks.Task FilteredSearchUsesExistingFailureMapping(int status, string code, string expected)
    {
        await using var fixture = await Fixture.CreateAsync((_, _) =>
            System.Threading.Tasks.Task.FromResult(Json((HttpStatusCode)status, JsonSerializer.Serialize(new { code }))),
            refreshResponse: () => Json(HttpStatusCode.Unauthorized, "{\"code\":\"SESSION_EXPIRED\"}"));
        var result = await fixture.Client.SearchAsync("alpha", new(projectIds: [Guid.NewGuid()]), "cursor", default);
        Assert.Equal(expected, result.GetType().Name);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async System.Threading.Tasks.Task NetworkFailureAndCancellationKeepExecutorBehavior()
    {
        await using var broken = await Fixture.CreateAsync((_, _) => throw new HttpRequestException());
        Assert.IsType<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.ServerUnavailable>(
            await broken.Client.SearchAsync("alpha", new(), null, default));
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await Fixture.CreateAsync(async (_, ct) =>
        {
            started.SetResult(); await System.Threading.Tasks.Task.Delay(Timeout.Infinite, ct);
            return Json(HttpStatusCode.OK, "{}");
        });
        var pending = fixture.Client.SearchAsync("alpha", new(), null, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Single(fixture.Requests);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Client.SearchAsync("alpha", new(), null, cts.Token));
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async System.Threading.Tasks.Task LegacyAdapterAcceptsEmptyFiltersAndRejectsUnsupportedFilters()
    {
        IDesktopWorkApiClient client = new WorkHubViewModelTests.FakeClient();
        Assert.IsType<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.Succeeded>(await client.SearchAsync("alpha", new(), null, default));
        Assert.IsType<DesktopWorkResult<IReadOnlyList<DesktopSearchResult>>.ValidationFailure>(
            await client.SearchAsync("alpha", new(projectIds: [Guid.NewGuid()]), null, default));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("repeat")]
    [InlineData("invalid")]
    [InlineData("expired")]
    [InlineData("forbidden")]
    public async System.Threading.Tasks.Task FilteredHubKeepsSnapshotAndStopsInvalidContinuation(string scenario)
    {
        var calls = 0;
        await using var fixture = await Fixture.CreateAsync((_, _) =>
        {
            var call = ++calls;
            if (call == 2 && scenario is "invalid" or "expired" or "forbidden")
                return System.Threading.Tasks.Task.FromResult(Json(scenario == "invalid" ? HttpStatusCode.BadRequest : scenario == "expired" ? HttpStatusCode.Gone : HttpStatusCode.Forbidden,
                    JsonSerializer.Serialize(new { code = scenario == "invalid" ? "SEARCH_CURSOR_INVALID" : "SEARCH_CURSOR_EXPIRED" })));
            return System.Threading.Tasks.Task.FromResult(Json(HttpStatusCode.OK,
                JsonSerializer.Serialize(new { items = new[] { Row("search") }, nextCursor = call == 1 || scenario == "repeat" ? "next" : (string?)null })));
        });
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.Activate(WorkHubArea.Search); await Ready(hub);
        var firstProject = Guid.NewGuid(); var secondProject = Guid.NewGuid();
        hub.SearchFilters = new(projectIds: [firstProject]); hub.SearchQuery = "alpha";
        await hub.SearchCommand.ExecuteAsync(); Assert.Single(hub.SearchResults);
        if (scenario == "changed")
        {
            hub.SearchFilters = new(projectIds: [secondProject]);
            Assert.Empty(hub.SearchResults); Assert.False(hub.HasMoreResults);
            await hub.SearchCommand.ExecuteAsync();
            Assert.Single(hub.SearchResults);
            Assert.DoesNotContain("cursor", SearchParameters(fixture.Requests[1].Uri).Keys);
            Assert.Equal(secondProject.ToString("D"), SearchParameters(fixture.Requests[1].Uri)["projectIds"]);
        }
        else
        {
            await hub.LoadMoreCommand.ExecuteAsync();
            Assert.Equal(firstProject.ToString("D"), SearchParameters(fixture.Requests[1].Uri)["projectIds"]);
            Assert.Equal("next", SearchParameters(fixture.Requests[1].Uri)["cursor"]);
            Assert.Equal(scenario is "repeat" or "invalid" or "expired" ? 1 : 0, hub.SearchResults.Count);
            if (scenario is "invalid" or "expired")
            {
                Assert.DoesNotContain("cursor", SearchParameters(fixture.Requests[2].Uri).Keys);
                Assert.Equal(firstProject.ToString("D"), SearchParameters(fixture.Requests[2].Uri)["projectIds"]);
            }
        }
        Assert.False(hub.HasMoreResults); Assert.False(hub.IsSearchLoading); Assert.Equal(scenario is "invalid" or "expired" ? 3 : 2, calls);
    }

    [Fact]
    public async System.Threading.Tasks.Task ChangingFilterCancelsPendingSearchAndRejectsLateResult()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0; CancellationToken oldToken = default;
        await using var fixture = await Fixture.CreateAsync(async (_, ct) =>
        {
            if (++calls == 1) { oldToken = ct; started.SetResult(); await release.Task; }
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { items = new[] { Row("search") } }));
        });
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.SearchQuery = "alpha";
        var pending = hub.SearchCommand.ExecuteAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        hub.SearchFilters = new(userIds: [Guid.NewGuid()]);
        Assert.True(oldToken.IsCancellationRequested);
        release.SetResult(); await pending;
        Assert.Empty(hub.SearchResults);
        await hub.SearchCommand.ExecuteAsync(); Assert.Single(hub.SearchResults);
        Assert.DoesNotContain("cursor", SearchParameters(fixture.Requests[1].Uri).Keys);
    }

    private static Dictionary<string, string> SearchParameters(Uri uri) => uri.Query.TrimStart('?').Split('&')
        .Select(part => part.Split('=', 2)).ToDictionary(part => part[0], part => Uri.UnescapeDataString(part[1]));
}
