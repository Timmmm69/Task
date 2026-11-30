using System.Net;
using System.Text.Json;
using Task.Desktop.ViewModels;
using Task.Desktop.Work;
using Task.Desktop.Projects;
using Task.Desktop.Tests.Employees;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.Tests.Work;

public sealed partial class DesktopWorkApiClientTests
{
    [Fact]
    public async AsyncTask SearchControlsCombineNamedProjectContactEmployeeDatesAndResetWithoutLosingText()
    {
        var user = EmployeePickerTests.User();
        var directory = new EmployeePickerTests.Directory { Search = (_, _, _) => AsyncTask.FromResult<DesktopWorkResult<IReadOnlyList<Task.Desktop.Administration.DesktopAdminUser>>>(new DesktopWorkResult<IReadOnlyList<Task.Desktop.Administration.DesktopAdminUser>>.Succeeded([user])) };
        var projects = new SearchProjects(); var contact = Guid.NewGuid();
        await using var fixture = await Fixture.CreateAsync((request, _) => AsyncTask.FromResult(Json(HttpStatusCode.OK,
            request.RequestUri!.AbsolutePath.EndsWith("contacts")
            ? JsonSerializer.Serialize(new { items = new[] { new { id = contact, version = 1, displayName = "Контакт", firstName = "Контакт", status = "active", lifecycleState = "active" } }, nextCursor = (string?)null })
            : "{\"items\":[],\"nextCursor\":\"page2\"}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use", "Project.Read", "User.Read", "Contact.Read"], searchProjects: projects, employeeDirectory: directory);
        Assert.NotEqual("Ничего не найдено", hub.SearchPageNotice?.Title);
        await hub.LoadSearchFilterValuesCommand.ExecuteAsync();
        Assert.Equal("Проект Альфа", Assert.Single(hub.SearchProjectChoices).Name);
        hub.SearchQuery = "alpha";
        hub.SearchProject = hub.SearchProjectChoices[0]; await hub.PendingFilterSearch;
        var first = SearchParameters(fixture.Requests.Last().Uri);
        Assert.Equal(SearchProjects.Id.ToString("D"), first["projectIds"]);
        hub.SearchContact = Assert.Single(hub.SearchContactChoices);
        hub.SearchFromDate = new DateTime(2026, 10, 17); hub.SearchToDate = new DateTime(2026, 10, 17);
        await hub.SearchEmployeePicker!.SearchAsync(); hub.SearchEmployeePicker.Candidate = user; Assert.True(hub.SearchEmployeePicker.ConfirmSelection());
        hub.SearchHasFiles = true; hub.SearchTypeFilter = "Проекты";
        await hub.PendingFilterSearch;
        var combined = SearchParameters(fixture.Requests.Last().Uri);
        Assert.Equal("alpha", combined["q"]); Assert.Equal(user.Id.ToString("D"), combined["userIds"]);
        Assert.Equal(contact.ToString("D"), combined["contactIds"]); Assert.Equal("true", combined["hasFiles"]); Assert.Equal("project", combined["types"]);
        Assert.Equal(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 10, 17), TimeZoneInfo.Local), DateTimeOffset.Parse(combined["from"]).UtcDateTime);
        Assert.Equal(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 10, 18), TimeZoneInfo.Local).AddTicks(-10), DateTimeOffset.Parse(combined["to"]).UtcDateTime);
        Assert.Contains("Проект Альфа", hub.SearchAppliedFiltersText);
        Assert.Empty(hub.SearchResults);
        await hub.ResetSearchFiltersCommand.ExecuteAsync(); await hub.PendingFilterSearch;
        Assert.Equal("alpha", hub.SearchQuery); Assert.Null(hub.SearchProject); Assert.Null(hub.SearchEmployeePicker.SelectedUserAccountId);
        var reset = SearchParameters(fixture.Requests.Last().Uri);
        Assert.Equal(new[] { "limit", "q" }, reset.Keys.Order().ToArray());
    }

    [Fact]
    public async AsyncTask SearchControlChangeStartsNewSnapshotAndRejectsLateResponse()
    {
        var started = new TaskCompletionSource(); var release = new TaskCompletionSource(); var calls = 0;
        await using var fixture = await Fixture.CreateAsync(async (_, _) =>
        {
            if (++calls == 1) { started.SetResult(); await release.Task; }
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { items = new[] { Row("search") }, nextCursor = calls == 2 ? "new-page" : (string?)null }));
        });
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.Activate(WorkHubArea.Search); await Ready(hub);
        hub.SearchQuery = "alpha"; var old = hub.SearchCommand.ExecuteAsync(); await started.Task;
        hub.SearchHasFiles = true;
        Assert.Empty(hub.SearchResults); Assert.False(hub.HasMoreResults); Assert.NotEqual("Ничего не найдено", hub.SearchPageNotice?.Title);
        await hub.PendingFilterSearch;
        release.SetResult(); await old;
        Assert.Single(hub.SearchResults); Assert.True(hub.HasMoreResults);
        await hub.LoadMoreCommand.ExecuteAsync();
        var last = SearchParameters(fixture.Requests.Last().Uri);
        Assert.Equal("new-page", last["cursor"]); Assert.Equal("true", last["hasFiles"]);
        Assert.Null(hub.SearchMessage); // Cancellation is silent.
    }

    [Fact]
    public async AsyncTask ScreenTypeFilterIsServerSideAndPaletteUsesIndependentQueryAndEmptyFilters()
    {
        var calls = 0;
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(HttpStatusCode.OK,
            JsonSerializer.Serialize(new { items = new[] { Row("search") }, nextCursor = "page" + ++calls }))));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.SearchQuery = "screen"; hub.SearchTypeFilter = "Проекты"; hub.SearchHasFiles = true; await hub.PendingFilterSearch;
        Assert.Equal("project", SearchParameters(fixture.Requests.Last().Uri)["types"]);
        Assert.Single(hub.SearchGroups); // Do not hide a server page with a second local group filter.
        hub.BeginPaletteSearch(); hub.SearchQuery = "palette"; await AsyncTask.Delay(350);
        var palette = SearchParameters(fixture.Requests.Last().Uri);
        Assert.Equal("palette", palette["q"]); Assert.False(palette.ContainsKey("types")); Assert.False(palette.ContainsKey("hasFiles")); Assert.False(palette.ContainsKey("cursor"));
        hub.EndPaletteSearch(); Assert.Equal("screen", hub.SearchQuery); Assert.False(hub.HasMoreResults);
        await hub.SearchCommand.ExecuteAsync();
        Assert.Equal("project", SearchParameters(fixture.Requests.Last().Uri)["types"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async AsyncTask SearchDictionariesNeverLoadWithoutPermissionsOrInPersonalMode(bool personal)
    {
        var directory = new EmployeePickerTests.Directory(); var projects = new SearchProjects();
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        using var hub = new WorkHubViewModel(fixture.Client, personal ? ["Search.Use", "Project.Read", "User.Read", "Contact.Read"] : ["Search.Use"], personal: personal, searchProjects: projects, employeeDirectory: directory);
        await hub.LoadSearchFilterValuesCommand.ExecuteAsync();
        if (hub.SearchEmployeePicker is { } picker) await picker.SearchAsync();
        Assert.Empty(fixture.Requests); Assert.Equal(0, directory.SearchCalls); Assert.Equal(0, projects.Calls);
        Assert.False(hub.CanChooseSearchProject); Assert.False(hub.CanChooseSearchEmployee);
        Assert.Equal(!personal, hub.ShowCorporateSearchFilters);
        hub.SearchQuery = "alpha"; hub.SearchHasFiles = true; await hub.SearchCommand.ExecuteAsync();
        if (personal) Assert.False(SearchParameters(fixture.Requests.Last().Uri).ContainsKey("hasFiles"));
    }

    [Fact]
    public async AsyncTask RevokedScopeClearsChoicesEmployeeAndFiltersAndCancelsLoading()
    {
        var directory = new EmployeePickerTests.Directory(); var projects = new SearchProjects();
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use", "Project.Read", "User.Read"], searchProjects: projects, employeeDirectory: directory);
        await hub.LoadSearchFilterValuesCommand.ExecuteAsync(); hub.SearchProject = Assert.Single(hub.SearchProjectChoices);
        hub.UpdateCapabilities(["Search.Use"]);
        Assert.Empty(hub.SearchProjectChoices); Assert.Null(hub.SearchProject); Assert.Empty(hub.SearchFilters.ProjectIds);
        Assert.False(hub.CanChooseSearchEmployee); Assert.Empty(hub.SearchEmployeePicker!.Results); Assert.Null(hub.SearchEmployeePicker.SelectedEmployee);
        await hub.LoadSearchFilterValuesCommand.ExecuteAsync(); Assert.Equal(1, projects.Calls);
    }

    [Fact]
    public async AsyncTask InvalidDatesAndFileTypeCombinationDoNotSendSearchRequests()
    {
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.SearchQuery = "alpha"; hub.SearchFromDate = new DateTime(2026, 10, 18); hub.SearchToDate = new DateTime(2026, 10, 17);
        await hub.PendingFilterSearch; Assert.Empty(fixture.Requests); Assert.NotNull(hub.SearchFilterError); Assert.False(hub.IsSearchLoading);
        hub.SearchToDate = null; hub.SearchTypeFilter = "Сотрудники"; hub.SearchHasFiles = true;
        await hub.PendingFilterSearch; Assert.Empty(fixture.Requests); Assert.Contains("несовместим", hub.SearchFilterError);
        hub.SearchFromDate = DateTime.MaxValue; await hub.PendingFilterSearch; Assert.Contains("Граница", hub.SearchFilterError);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async AsyncTask DictionaryFailureKeepsOtherFiltersAndSearchFailuresStopLoading(HttpStatusCode code)
    {
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(code, "{\"code\":\"FORBIDDEN\"}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use", "Contact.Read"]);
        hub.SearchFromDate = new DateTime(2026, 10, 17);
        await hub.LoadSearchFilterValuesCommand.ExecuteAsync(); Assert.NotNull(hub.SearchFilterValuesMessage); Assert.NotNull(hub.SearchFromDate);
        hub.SearchQuery = "alpha"; await hub.SearchCommand.ExecuteAsync();
        Assert.False(hub.IsSearchLoading); Assert.Empty(hub.SearchResults); Assert.NotEqual("Ничего не найдено", hub.SearchPageNotice?.Title);
        hub.UpdateConnectivity(false); Assert.False(hub.SearchCommand.CanExecute(null));
    }
    [Fact]
    public async AsyncTask LateDictionaryResponseAfterPermissionRevocationCannotRestoreNames()
    {
        var started = new TaskCompletionSource(); var release = new TaskCompletionSource();
        var projects = new SearchProjects();
        projects.Handler = async (_, _) => { started.SetResult(); await release.Task; return projects.Projects; };
        await using var fixture = await Fixture.CreateAsync((_, _) => AsyncTask.FromResult(Json(HttpStatusCode.OK, "{\"items\":[]}")));
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use", "Project.Read"], searchProjects: projects);
        var pending = hub.LoadSearchFilterValuesCommand.ExecuteAsync(); await started.Task;
        hub.UpdateCapabilities(["Search.Use"]); release.SetResult(); await pending;
        Assert.Empty(hub.SearchProjectChoices); Assert.Null(hub.SearchProject); Assert.Null(hub.SearchFilterValuesMessage);
    }

    [Fact]
    public async AsyncTask LatePaletteResponseCannotReplaceRestoredScreenSnapshot()
    {
        var paletteStarted = new TaskCompletionSource(); var paletteRelease = new TaskCompletionSource();
        await using var fixture = await Fixture.CreateAsync(async (request, _) =>
        {
            var palette = SearchParameters(request.RequestUri!)["q"] == "palette";
            if (palette) { paletteStarted.SetResult(); await paletteRelease.Task; }
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { items = new[] { new { objectId = Guid.NewGuid(), objectType = "task", title = palette ? "palette" : "screen", version = 1, updatedAt = DateTimeOffset.UtcNow } }, nextCursor = "cursor" }));
        });
        using var hub = new WorkHubViewModel(fixture.Client, ["Search.Use"]);
        hub.Activate(WorkHubArea.Search); await Ready(hub);
        hub.SearchQuery = "screen"; hub.SearchHasFiles = true; await hub.PendingFilterSearch;
        hub.BeginPaletteSearch(); hub.SearchQuery = "palette";
        await paletteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        hub.EndPaletteSearch(); await hub.PendingFilterSearch;
        Assert.Equal("screen", Assert.Single(hub.SearchResults).Title);
        paletteRelease.SetResult(); await AsyncTask.Delay(100);
        Assert.Equal("screen", Assert.Single(hub.SearchResults).Title);
        Assert.True(hub.HasMoreResults); Assert.False(hub.IsSearchLoading);
        Assert.Equal("true", SearchParameters(fixture.Requests.Last().Uri)["hasFiles"]);
    }

}
