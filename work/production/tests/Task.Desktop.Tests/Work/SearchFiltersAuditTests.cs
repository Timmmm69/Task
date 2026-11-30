using System.Net;
using System.Text.Json;
using Task.Desktop.ViewModels;
using Task.Desktop.Work;
using Task.Desktop.Tests.Employees;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.Tests.Work;

public sealed partial class DesktopWorkApiClientTests
{
    [Fact]
    public async AsyncTask ManualSearchCancelsQueuedFilterSearchBeforePagination()
    {
        var nextStarted = new TaskCompletionSource(); var nextRelease = new TaskCompletionSource();
        var firstId = Guid.NewGuid(); var secondId = Guid.NewGuid();
        await using var fixture = await Fixture.CreateAsync(async (request, _) =>
        {
            var more = SearchParameters(request.RequestUri!).ContainsKey("cursor");
            if (more) { nextStarted.SetResult(); await nextRelease.Task; }
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new
            {
                items = new[] { new { objectId = more ? secondId : firstId,
                objectType = "task", title = "alpha", version = 1, updatedAt = DateTimeOffset.UtcNow } },
                nextCursor = more ? null : "next"
            }));
        });
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.Activate(WorkHubArea.Search); await Ready(hub); hub.SearchQuery = "alpha";
        hub.SearchHasFiles = true;
        await hub.SearchCommand.ExecuteAsync();
        var next = hub.LoadMoreCommand.ExecuteAsync();
        await nextStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try { await hub.PendingFilterSearch; }
        finally { nextRelease.TrySetResult(); }
        await next;
        Assert.Equal(2, fixture.Requests.Count);
        Assert.Equal(new[] { firstId, secondId }, hub.SearchResults.Select(result => result.ObjectId));
        Assert.False(hub.HasMoreResults); Assert.False(hub.IsSearchLoading);
    }

    [Fact]
    public async AsyncTask RepeatedCursorFailureStopsAfterOneFreshPageAttempt()
    {
        var calls = 0;
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(++calls == 1
            ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { items = new[] { Row("search") }, nextCursor = "expired" }))
            : Json(HttpStatusCode.Gone, "{\"code\":\"SEARCH_CURSOR_EXPIRED\"}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.Activate(WorkHubArea.Search); await Ready(hub); hub.SearchQuery = "alpha";
        await hub.SearchCommand.ExecuteAsync(); await hub.LoadMoreCommand.ExecuteAsync();
        Assert.Equal(3, calls); Assert.Empty(hub.SearchResults); Assert.False(hub.HasMoreResults); Assert.False(hub.IsSearchLoading);
        Assert.DoesNotContain("cursor", SearchParameters(fixture.Requests.Last().Uri).Keys);
        Assert.NotNull(hub.SearchMessage);
    }

    [Fact]
    public async AsyncTask PaletteEmptyStateIgnoresInvalidScreenFilters()
    {
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.SearchFromDate = new DateTime(2026, 10, 18); hub.SearchToDate = new DateTime(2026, 10, 17);
        hub.BeginPaletteSearch(); hub.SearchQuery = "alpha";
        await hub.SearchCommand.ExecuteAsync();
        Assert.Equal("Ничего не найдено", hub.SearchPageNotice?.Title);
        Assert.Equal(new[] { "limit", "q" }, SearchParameters(fixture.Requests.Last().Uri).Keys.Order().ToArray());
    }

    [Theory]
    [InlineData("Без конечного статуса", "active")]
    [InlineData("Завершены / отменены / неактивны", "completed")]
    public async AsyncTask LifecycleControlsSerializeAndResetWithOtherFilters(string choice, string token)
    {
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.SearchQuery = "alpha"; hub.SearchLifecycleFilter = choice;
        await hub.PendingFilterSearch;
        Assert.Equal(token, SearchParameters(fixture.Requests.Last().Uri)["lifecycle"]);
        Assert.Contains(choice, hub.SearchAppliedFiltersText);
        await hub.ResetSearchFiltersCommand.ExecuteAsync(); await hub.PendingFilterSearch;
        Assert.Equal("alpha", hub.SearchQuery); Assert.Empty(hub.SearchFilters.Lifecycle);
        Assert.DoesNotContain("lifecycle", SearchParameters(fixture.Requests.Last().Uri).Keys);
    }

    [Fact]
    public async AsyncTask FilterSequenceRetainsSnapshotRejectsLatePageAndRestoresOriginalQuery()
    {
        var user = EmployeePickerTests.User();
        var directory = new EmployeePickerTests.Directory { Search = (_, _, _) => AsyncTask.FromResult<DesktopWorkResult<IReadOnlyList<Task.Desktop.Administration.DesktopAdminUser>>>(new DesktopWorkResult<IReadOnlyList<Task.Desktop.Administration.DesktopAdminUser>>.Succeeded([user])) };
        var lateStarted = new TaskCompletionSource(); var lateRelease = new TaskCompletionSource();
        var originalId = Guid.NewGuid(); var filteredId = Guid.NewGuid(); var late = false;
        await using var fixture = await Fixture.CreateAsync(async (request, _) =>
        {
            var query = SearchParameters(request.RequestUri!);
            var filtered = query.ContainsKey("projectIds");
            if (late && query.ContainsKey("cursor")) { late = false; lateStarted.SetResult(); await lateRelease.Task; }
            var id = filtered ? filteredId : originalId;
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { items = new[] { new { objectId = id, objectType = "task", title = filtered ? "filtered" : "original", version = 1, updatedAt = DateTimeOffset.UtcNow } }, nextCursor = query.ContainsKey("cursor") ? (string?)null : filtered ? "filtered-page" : "original-page" }));
        });
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use", "Project.Read", "User.Read"], searchProjects: new SearchProjects(), employeeDirectory: directory);
        hub.Activate(WorkHubArea.Search); await Ready(hub); hub.SearchQuery = "alpha";
        await hub.SearchCommand.ExecuteAsync(); await hub.LoadMoreCommand.ExecuteAsync();
        Assert.Single(hub.SearchResults); // Duplicate item on page two is suppressed.
        await hub.LoadSearchFilterValuesCommand.ExecuteAsync();
        hub.SearchProject = Assert.Single(hub.SearchProjectChoices); await hub.PendingFilterSearch;
        late = true; var oldPage = hub.LoadMoreCommand.ExecuteAsync(); await lateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await hub.SearchEmployeePicker!.SearchAsync(); hub.SearchEmployeePicker.Candidate = user; Assert.True(hub.SearchEmployeePicker.ConfirmSelection());
        hub.SearchFromDate = new DateTime(2026, 10, 17); await hub.PendingFilterSearch;
        Assert.DoesNotContain("cursor", SearchParameters(fixture.Requests.Last().Uri).Keys);
        lateRelease.SetResult(); await oldPage;
        Assert.Equal(filteredId, Assert.Single(hub.SearchResults).ObjectId); Assert.True(hub.HasMoreResults);
        await hub.LoadMoreCommand.ExecuteAsync();
        var next = SearchParameters(fixture.Requests.Last().Uri);
        Assert.Equal("filtered-page", next["cursor"]); Assert.Equal(user.Id.ToString("D"), next["userIds"]); Assert.True(next.ContainsKey("from"));
        Assert.Single(hub.SearchResults); Assert.False(hub.HasMoreResults); Assert.False(hub.IsSearchLoading);
        await hub.ResetSearchFiltersCommand.ExecuteAsync(); await hub.PendingFilterSearch;
        Assert.Equal(originalId, Assert.Single(hub.SearchResults).ObjectId);
        Assert.Equal(new[] { "limit", "q" }, SearchParameters(fixture.Requests.Last().Uri).Keys.Order().ToArray());
    }

    [Fact]
    public async AsyncTask TaskGroupFilterIncludesCalendarEvents()
    {
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.SearchQuery = "alpha"; hub.SearchTypeFilter = "Задачи";
        await hub.PendingFilterSearch;
        Assert.Equal("calendar_event,task", SearchParameters(Assert.Single(fixture.Requests).Uri)["types"]);
    }

    [Fact]
    public async AsyncTask InvalidFiltersDisableFindAndNotifyCommandWhenCorrected()
    {
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.SearchQuery = "alpha";
        var changes = 0; hub.SearchCommand.CanExecuteChanged += (_, _) => changes++;
        hub.SearchFromDate = new DateTime(2026, 10, 18); hub.SearchToDate = new DateTime(2026, 10, 17);
        Assert.False(hub.SearchCommand.CanExecute(null));
        hub.SearchToDate = new DateTime(2026, 10, 18);
        Assert.True(hub.SearchCommand.CanExecute(null)); Assert.True(changes > 0);
        await hub.PendingFilterSearch;
    }

    [Fact]
    public async AsyncTask SearchForbiddenPurgesDictionaryNamesAndSelectedFilters()
    {
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(HttpStatusCode.Forbidden, "{\"code\":\"FORBIDDEN\"}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use", "Project.Read"], searchProjects: new SearchProjects());
        await hub.LoadSearchFilterValuesCommand.ExecuteAsync();
        hub.SearchProject = Assert.Single(hub.SearchProjectChoices);
        hub.SearchQuery = "alpha"; await hub.SearchCommand.ExecuteAsync();
        Assert.Empty(hub.SearchProjectChoices); Assert.Null(hub.SearchProject);
        Assert.Empty(hub.SearchFilters.ProjectIds); Assert.Empty(hub.SearchResults);
        Assert.DoesNotContain("Альфа", hub.SearchAppliedFiltersText); Assert.False(hub.IsSearchLoading);
    }
}
