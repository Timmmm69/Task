using System.IO;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Task.Application.Calendar;
using Task.Desktop.Calendar;
using Task.Desktop.Modes;
using Task.Desktop.Personal;
using Task.Desktop.Projects;
using Task.Desktop.TaskApi;
using Task.Desktop.ViewModels;
using Task.Domain;
using Task.Domain.Recurrence;
using Task.Domain.Reminders;

namespace Task.Desktop.Tests.Personal;

public sealed class PersonalPlanningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Task-planning-tests", Guid.NewGuid().ToString("N"));
    private PersonalDataPaths Paths => new(_root);
    private readonly Clock _clock = new(new(2026, 10, 5, 8, 0, 0, TimeSpan.Zero));
    internal const string RemoveDeadlineSchema = """
        ALTER TABLE personal_events DROP COLUMN lifecycle;
        DROP TABLE personal_event_series;
        ALTER TABLE tasks DROP COLUMN scheduled_end_date;
        ALTER TABLE tasks DROP COLUMN calendar_note_date;
        ALTER TABLE tasks DROP COLUMN planning_month;
        DROP INDEX personal_task_deadline_reminder;
        ALTER TABLE personal_reminders DROP COLUMN managed_source;
        ALTER TABLE tasks DROP COLUMN deadline_date;
        ALTER TABLE tasks DROP COLUMN deadline_zone;
        ALTER TABLE tasks DROP COLUMN deadline_reminder_offset;
        ALTER TABLE tasks DROP COLUMN deadline_reminder_time;
        ALTER TABLE tasks DROP COLUMN deadline_suppressed_due;
        DROP TABLE personal_task_commands;
        DELETE FROM personal_metadata WHERE key='DeadlineReminderBackfillV5';
        """;
    internal const string RemovePlanningSchema = RemoveDeadlineSchema + """
        DROP VIEW personal_objects; DROP INDEX personal_tasks_active; DROP INDEX personal_projects_active;
        DROP TABLE object_links; DROP TABLE personal_file_locations; DROP TABLE personal_catalog;
        DROP TABLE personal_contacts; DROP TABLE personal_lifecycle; DROP TABLE personal_workspace_settings;
        DROP TRIGGER personal_task_project_insert; DROP TRIGGER personal_task_project_update;
        DROP TABLE personal_notifications; DROP TABLE personal_reminders; DROP TABLE personal_occurrences;
        DROP TABLE personal_series; DROP TABLE personal_events; DROP TABLE personal_projects; DROP TABLE personal_recurrence_commands;
        """;
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async System.Threading.Tasks.Task CalendarAgenda_FiltersWithoutChangingTotalsAndCompletesPersistedTasks()
    {
        var date = new DateOnly(2026, 11, 28);
        var timed = date.ToDateTime(new TimeOnly(9, 7), DateTimeKind.Utc);
        using var store = Open();
        var dated = store.Create(new("Проверить поставку", DesktopTaskPriority.Normal, startAtUtc: timed,
            card: new() { ScheduledDate = date, StartTimeLocal = new(9, 7), ScheduleTimeZone = "UTC", PlannedDurationMinutes = 30 }));
        var plan = store.Create(new("Сверить счета", DesktopTaskPriority.Normal, card: new() { PlanningMonth = "2026-11" }));
        using var calendar = new CalendarViewModel(new PersonalCalendarClient(store), ["Calendar.Read", "CalendarEvent.Create"],
            TimeZoneInfo.Utc, date.ToDateTime(TimeOnly.MinValue), personal: true)
        { AgendaTasks = new PersonalTasksClient(store) };
        await calendar.ActivateAsync();
        await calendar.DayModeCommand.ExecuteAsync();

        var row = Assert.Single(calendar.AgendaHours.Single(hour => hour.Label == "09:00").Items);
        Assert.Equal(dated.Id, row.Id);
        Assert.StartsWith("09:07", row.TimeText, StringComparison.Ordinal);
        calendar.AgendaQuery = "отсутствующая запись";
        Assert.True(calendar.HasNoFilterMatches);
        Assert.Equal(1, calendar.AgendaTotals.Remaining);
        calendar.AgendaQuery = "";

        await calendar.CompleteAgendaTaskCommand.ExecuteAsync(row);
        Assert.Equal(DesktopTaskStatus.Completed, store.Get(dated.Id)!.Status);
        Assert.Equal(1, calendar.AgendaTotals.Completed);
        calendar.ShowFinished = false;
        Assert.Empty(calendar.AgendaHours.SelectMany(hour => hour.Items));
        Assert.Equal(1, calendar.AgendaTotals.Completed);

        await calendar.MonthModeCommand.ExecuteAsync();
        Assert.Equal(plan.Id, Assert.Single(calendar.VisibleMonthPlans).Id);
        Assert.Equal(new CalendarTotals(1, 1, 0), calendar.AgendaTotals);
        Assert.DoesNotContain(calendar.AgendaDays.SelectMany(day => day.Items), item => item.Id == plan.Id);
        var monthDraft = new TaskEditorViewModel(TaskEditorMode.Create, personal: true);
        monthDraft.SeedCalendarPosition(calendar.MonthPosition);
        Assert.Equal("2026-11", monthDraft.Card.PlanningMonthText);
        Assert.False(monthDraft.Card.DerivePlanningMonth);
        Assert.Equal("", monthDraft.Card.Date);
    }
    [Fact]
    public void PlanningMonth_RestartPatchClearAndTransition()
    {
        Guid id;
        using (var store = Open())
            id = store.Create(new("Month only", DesktopTaskPriority.Normal, card: new() { PlanningMonth = "2026-12" })).Id;

        using var restarted = Open();
        var task = restarted.Get(id)!;
        Assert.Equal("2026-12", task.Card!.EffectivePlanningMonth);
        Assert.Null(task.Card.ScheduledDate);
        Assert.Null(task.Card.DeadlineDate);
        Assert.Null(task.StartAtUtc);
        Assert.Null(task.DeadlineAtUtc);
        Assert.Empty(restarted.Reminders());
        var editor = new TaskCardEditor(task.Card, personal: true) { Description = "edit in card" };
        var edited = editor.Build(null);
        Assert.Equal("2026-12", edited.PlanningMonth);
        Assert.DoesNotContain("planningMonth", editor.Patch(edited)!);
        Assert.Null(edited.Apply(editor.Patch(edited with { PlanningMonth = null })).PlanningMonth);
        task = restarted.Patch(new(id, task.Version, cardPatch: """{"scheduledDate":"2027-01-01","description":"detail"}"""));
        Assert.Equal("2026-12", task.Card!.EffectivePlanningMonth);
        task = restarted.Transition(new(id, task.Version, DesktopTaskStatus.InProgress));
        Assert.Equal("2026-12", task.Card!.PlanningMonth);
        task = restarted.Patch(new(id, task.Version, cardPatch: """{"planningMonth":null}"""));
        Assert.Null(task.Card!.PlanningMonth);
        Assert.Equal("2027-01", task.Card.EffectivePlanningMonth);
        Assert.Equal("detail", task.Card.Description);
    }

    [Fact]
    public void Range_RestartOverlapMoveResizeAndCompleteOneTask()
    {
        using (var old = new PersonalDatabase(Paths, targetVersion: 10)) { }
        var first = new DateOnly(2026, 12, 14);
        var card = new TaskCardContent
        {
            ScheduledDate = first,
            ScheduledEndDate = first.AddDays(4),
            DeadlineDate = first.AddDays(7),
            DeadlineTimeZone = "UTC",
            PlannedDurationMinutes = 30
        };
        Guid id;
        using (var store = Open()) id = store.Create(new("Отчёт", DesktopTaskPriority.Normal, card: card)).Id;
        using var reopened = Open();
        var task = reopened.Get(id)!;
        Assert.Equal(first.AddDays(4), task.Card!.ScheduledEndDate);
        for (int offset = -1; offset <= 5; offset++)
        {
            var day = first.AddDays(offset);
            var start = new DateTimeOffset(day.ToDateTime(default), TimeSpan.Zero);
            Assert.Equal(offset is >= 0 and <= 4, PersonalDayPlan.Includes(task, day, TimeZoneInfo.Utc));
            Assert.Equal(offset is >= 0 and <= 4 ? 1 : 0, reopened.Schedule(start, start.AddDays(1), "UTC").Count);
        }
        var move = CalendarViewModel.MoveRange(task, 15, null);
        var moved = reopened.Patch(move);
        Assert.Equal(new DateOnly(2027, 1, 2), moved.Card!.ScheduledEndDate);
        Assert.Equal(card.DeadlineDate, moved.Card.DeadlineDate);
        Assert.Equal(30, moved.Card.PlannedDurationMinutes);
        Assert.Throws<PersonalVersionConflictException>(() => reopened.Patch(CalendarViewModel.MoveRange(task, 3, null)));
        var resized = reopened.Patch(CalendarViewModel.MoveRange(moved, 2, "start"));
        Assert.Equal(new DateOnly(2026, 12, 31), resized.Card!.ScheduledDate);
        Assert.Equal(moved.Card.ScheduledEndDate, resized.Card.ScheduledEndDate);
        Assert.Throws<ArgumentException>(() => CalendarViewModel.MoveRange(resized, -3, "end"));
        reopened.Transition(new(id, resized.Version, DesktopTaskStatus.Completed));
        Assert.Equal(DesktopTaskStatus.Completed, Assert.Single(reopened.List()).Status);
        Assert.Null(card.Apply("""{"scheduledDate":null}""").ScheduledEndDate);
        Assert.DoesNotContain("scheduledEndDate", new TaskCardContent().ToJson());
    }

    [Fact]
    public async System.Threading.Tasks.Task InlineRepeat_AttachesOriginalAndPreservesMonthRangeDeadlineAndExceptions()
    {
        var start = new DateOnly(2026, 12, 1);
        using var store = Open();
        var tasks = new PersonalTasksClient(store);
        using var pane = new RecurrencePaneViewModel(new PersonalRecurrenceClient(store), store.LocalActorId, true, tasks);
        var editor = new TaskEditorViewModel(TaskEditorMode.Create, personal: true) { Title = "Отчёт", DeadlineText = "07.12.2026" };
        editor.Card.Date = "01.12.2026";
        editor.Card.EndDate = "05.12.2026";
        editor.Repeat.Index = 5;
        var command = editor.BuildCreateCommand();
        Assert.NotNull(command);
        var saved = Assert.IsType<DesktopTaskWriteResult<DesktopTaskDto>.Succeeded>(await pane.SaveInlineAsync(editor, null, command, null, default));
        Assert.NotNull(saved.Value.RecurrenceSeriesId);
        await pane.SaveInlineAsync(editor, null, command, null, default);
        var series = Assert.Single(store.RecurrenceSeries());
        var rows = store.List().OrderBy(t => t.Card!.ScheduledDate).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.Equal(saved.Value.Id, rows[0].Id);
        Assert.All(rows, row =>
        {
            Assert.Equal(series.Id, row.RecurrenceSeriesId);
            Assert.Equal(5, row.Card!.ScheduledEndDate!.Value.Day);
            Assert.Equal(7, row.Card.DeadlineDate!.Value.Day);
            Assert.Null(row.DeadlineAtUtc);
        });
        store.Patch(new(rows[2].Id, 1, title: DesktopTaskField<string>.From("Исключение")));
        var change = series.Definition with
        {
            Edit = new(rows[1].Id, 1, RecurrenceChangeScope.ThisAndFuture),
            Template = series.Definition.Template with { Title = "Новый отчёт" }
        };
        store.ExecuteRecurrence(new DesktopRecurrenceCommand.Save(series.Id, series.Version, change, "edit-future"));
        Assert.Equal("Отчёт", store.Get(rows[0].Id)!.Title);
        Assert.Equal("Новый отчёт", store.Get(rows[1].Id)!.Title);
        Assert.Equal("Исключение", store.Get(rows[2].Id)!.Title);
        Assert.Throws<PersonalVersionConflictException>(() =>
            store.ExecuteRecurrence(new DesktopRecurrenceCommand.Save(series.Id, series.Version, change, "conflict")));
        var updated = Assert.Single(store.RecurrenceSeries());
        var delete = updated.Definition with { Edit = new(rows[1].Id, 2, RecurrenceChangeScope.ThisAndFuture, true) };
        store.ExecuteRecurrence(new DesktopRecurrenceCommand.Save(updated.Id, updated.Version, delete, "trash-future"));
        Assert.Null(store.Get(rows[1].Id));
        Assert.Equal(2, store.List().Count);
        Assert.Equal("Исключение", store.Get(rows[2].Id)!.Title);
    }

    [Fact]
    public async System.Threading.Tasks.Task InlineRepeat_WeekendStartUsesFirstMatchingDayWithoutExtraTask()
    {
        using var store = Open();
        using var pane = new RecurrencePaneViewModel(new PersonalRecurrenceClient(store), store.LocalActorId, true, new PersonalTasksClient(store));
        var editor = new TaskEditorViewModel(TaskEditorMode.Create, personal: true) { Title = "По будням" };
        editor.Card.Date = "12.12.2026";
        editor.Repeat.Index = 2;
        var saved = Assert.IsType<DesktopTaskWriteResult<DesktopTaskDto>.Succeeded>(
            await pane.SaveInlineAsync(editor, null, editor.BuildCreateCommand(), null, default));
        var first = new DateOnly(2026, 12, 14);
        Assert.Equal(first, saved.Value.Card!.ScheduledDate);
        Assert.Equal(saved.Value.Id, Assert.Single(store.List(), row => row.Card!.ScheduledDate == first).Id);
        Assert.All(store.List(), row => Assert.False(row.Card!.ScheduledDate!.Value.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday));
    }

    [Fact]
    public void EventRepeat_RestartPreservesWallTimeAndSkipsExceptionsAcrossHorizon()
    {
        var day = new DateOnly(2026, 3, 1);
        var pattern = new RepeatPattern("weekly", 1, [7], [], null, null, day, null, 14);
        var start = new DateTimeOffset(2026, 3, 1, 14, 0, 0, TimeSpan.Zero);
        var draft = new DesktopCalendarEventCommand(null, "Сверка", null, day, false, start, start.AddHours(1),
            "America/New_York", Repeat: new(pattern));
        Guid id;
        using (var db = Open()) id = db.SaveEvent(null, null, draft).Id;
        using var store = Open();
        Assert.Empty(store.List());
        var rows = store.Events().OrderBy(e => e.EventDate).ToArray();
        Assert.Equal(9, rows.Length);
        Assert.Equal(13, rows[1].StartAtUtc!.Value.Hour);
        var first = store.GetEvent(id)!;
        var exception = store.SaveEvent(id, 1, draft with { Repeat = first.Repeat, Title = "Персональная сверка" });
        Assert.Throws<PersonalVersionConflictException>(() => store.SaveEvent(id, 1, draft));
        var second = store.GetEvent(rows[1].Id)!;
        store.SaveEvent(second.Id, 1, draft with
        {
            EventDate = second.EventDate,
            StartAtUtc = second.StartAtUtc,
            EndAtUtc = second.EndAtUtc,
            Title = "Новая сверка",
            Repeat = second.Repeat! with { Scope = RecurrenceChangeScope.EntireSeries }
        });
        store.ExtendEvents(day.AddDays(140));
        store.ExtendEvents(day.AddDays(140));
        Assert.Equal(14, store.Events().Count);
        Assert.Equal(13, store.Events().Count(e => e.Title == "Новая сверка"));
        Assert.Equal(exception.Title, store.GetEvent(id)!.Title);
        var third = store.GetEvent(rows[2].Id)!;
        store.TrashEvent(third.Id, third.Version, third.Repeat! with { Scope = RecurrenceChangeScope.ThisAndFuture });
        store.ExtendEvents(day.AddDays(200));
        Assert.Equal(2, store.Events().Count);
    }

    [Fact]
    public void EventRepeat_CountAfterPatternChangeExcludesOlderDates()
    {
        using var store = Open();
        var day = new DateOnly(2026, 12, 14);
        var pattern = new RepeatPattern("weekly", 1, [1], [], null, null, day, null, null);
        var draft = new DesktopCalendarEventCommand(null, "Обзор", null, day, true, null, null, "UTC", Repeat: new(pattern));
        store.SaveEvent(null, null, draft);
        var fourth = store.Events().Single(e => e.EventDate == day.AddDays(21));
        var monthly = new RepeatPattern("monthly", 1, [], [fourth.EventDate.Day], null, null, fourth.EventDate, null, 6);
        store.SaveEvent(fourth.Id, fourth.Version, draft with
        {
            EventDate = fourth.EventDate,
            Repeat = fourth.Repeat! with { Pattern = monthly, Scope = RecurrenceChangeScope.ThisAndFuture }
        });
        store.ExtendEvents(day.AddDays(115));
        store.ExtendEvents(day.AddDays(220));
        var rows = store.Events();
        Assert.Equal(9, rows.Count);
        Assert.Equal(6, rows.Count(row => row.EventDate >= fourth.EventDate));
        Assert.Equal(9, rows.DistinctBy(row => row.EventDate).Count());
    }

    [Fact]
    public void RepeatChoices_AreLocalizedAndSkipMissingWeekdaysAndLeapDays()
    {
        var picker = new RepeatEditor();
        picker.SetDate(new DateOnly(2026, 12, 14));
        Assert.Equal("Еженедельно (каждый понедельник)", picker.Choices[3]);
        Assert.Equal("Ежемесячно (второй понедельник)", picker.Choices[4]);
        Assert.Equal("Ежегодно (14 декабря)", picker.Choices[6]);
        picker.Index = 4;
        Assert.Equal(new DateOnly(2027, 1, 11), picker.Build()!.Preview().Skip(1).First());
        picker.SetDate(new DateOnly(2026, 11, 30));
        Assert.Equal(new DateOnly(2027, 3, 29), picker.Build()!.Preview().Skip(1).First());
        picker.SetDate(new DateOnly(2028, 2, 29));
        picker.Index = 6;
        Assert.Equal(new DateOnly(2032, 2, 29), picker.Build()!.Preview().Skip(1).First());
        picker.Index = 7;
        picker.Unit = 1;
        picker.Days[4].Selected = true;
        picker.Termination = 2;
        picker.Count = "3";
        picker.Interval = "2";
        Assert.Equal(3, picker.Build()!.Preview().Count());
    }

    private PersonalTaskStore Open() => new(Paths, _clock);
    private void Sql(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Paths.DatabasePath, Pooling = false }.ToString());
        connection.Open(); using var c = connection.CreateCommand(); c.CommandText = sql; c.ExecuteNonQuery();
    }
    private static string Key() => Guid.NewGuid().ToString("N");
    private static RecurrenceDefinition Definition(PersonalTaskStore store, string frequency = "daily", bool allDay = false) => new()
    {
        Frequency = frequency == "workdays" ? "daily" : frequency,
        Interval = 1,
        Weekdays = frequency == "workdays" ? [1, 2, 3, 4, 5] : frequency == "weekly" ? [1, 3] : [],
        MonthDays = frequency is "monthly" or "yearly" ? [5] : [],
        MonthOfYear = frequency == "yearly" ? 10 : null,
        OccurrenceStartDate = new(2026, 10, 5),
        LocalStartTime = allDay ? null : new(9, 0),
        TimeZone = "UTC",
        Template = new() { Title = "Local recurring", Description = "Saved template", AuthorUserId = store.LocalActorId, PlannedDurationMinutes = allDay ? null : 45 }
    };
    private DesktopRecurrenceSeries CreateSeries(PersonalTaskStore store, RecurrenceDefinition definition) =>
        store.ExecuteRecurrence(new DesktopRecurrenceCommand.Save(null, null, definition, Key())).Series!;
    private static IReadOnlyList<RecurrenceOccurrenceDetails> Occurrences(PersonalTaskStore store, Guid id) =>
        store.ExecuteRecurrence(new DesktopRecurrenceCommand.Occurrences(id)).Occurrences!;
    [Theory]
    [InlineData("trash", "restore", "trashed")]
    [InlineData("archive", "unarchive", "archived")]
    public void Recurrence_HiddenOccurrenceDoesNotBreakListOrRegenerate(string action, string restore, string lifecycle)
    {
        using var store = Open();
        var series = CreateSeries(store, Definition(store) with { MaxOccurrences = 3 });
        var original = Occurrences(store, series.Id);
        var hidden = original[0];
        store.ChangeWorkspaceLifecycle(hidden.TaskId, hidden.TaskVersion, action);
        Assert.Equal(2, Occurrences(store, series.Id).Count);
        Assert.DoesNotContain(Occurrences(store, series.Id), o => o.TaskId == hidden.TaskId);

        var saved = store.ExecuteRecurrence(new DesktopRecurrenceCommand.Save(series.Id, series.Version, series.Definition, Key()));
        Assert.Equal(0, saved.GeneratedCount);
        var item = store.WorkspaceLifecycle(lifecycle).Single(o => o.ObjectId == hidden.TaskId);
        store.ChangeWorkspaceLifecycle(item.ObjectId, item.Version, restore);
        Assert.Equal(original.Select(o => o.TaskId).Order(), Occurrences(store, series.Id).Select(o => o.TaskId).Order());
    }

    [Fact]
    public void ProjectLinks_MigrationPreservesCatalogTreeAndLocationsAndRollsBackOnFailure()
    {
        var folder = Guid.NewGuid();
        var file = Guid.NewGuid();
        using (var previous = new PersonalDatabase(Paths, targetVersion: 9))
        {
            using var command = previous.Connection.CreateCommand();
            command.CommandText = """
                INSERT INTO personal_catalog VALUES($folder,2,'Root','virtual_folder',NULL,NULL,'active','2026-01-01');
                INSERT INTO personal_catalog VALUES($file,3,'Document','file_reference',NULL,$folder,'active','2026-01-01');
                INSERT INTO personal_file_locations VALUES($location,$file,'C:\Docs\document.pdf');
                """;
            command.Parameters.AddWithValue("$folder", folder.ToString("D"));
            command.Parameters.AddWithValue("$file", file.ToString("D"));
            command.Parameters.AddWithValue("$location", Guid.NewGuid().ToString("D"));
            command.ExecuteNonQuery();
        }
        Assert.Throws<IOException>(() => new PersonalDatabase(Paths, stage =>
        {
            if (stage == "migration-commit") throw new IOException();
        }));
        Assert.Equal(9, PersonalDatabaseValidation.ValidateFile(Paths.DatabasePath));
        using var store = Open();
        Assert.Equal(folder, store.CatalogItem(file)!.ParentId);
        Assert.Equal(3, store.CatalogItem(file)!.Version);
        Assert.Equal(@"C:\Docs\document.pdf", store.PersonalLocation(file)!.RawPath);
    }

    [Fact]
    public async System.Threading.Tasks.Task ProjectLinks_AttachRenameRelocateAndUnlinkWithoutDeletingFiles()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "contract.pdf");
        var moved = Path.Combine(_root, "renamed.pdf");
        File.WriteAllText(path, "original");
        using var store = Open();
        var project = store.SaveProject(new(Guid.Empty, 0, "Files", null, DesktopProjectStatus.Active, null, null));
        using var vm = new PersonalPlanningViewModel(store);
        var files = vm.ProjectFiles;
        Assert.True(files.CanAttachPaths);
        await files.AttachPathsCommand.ExecuteAsync(new[] { path, _root, path });
        Assert.Equal(2, files.Items.Count);
        Assert.Equal(3, vm.SelectedProject!.Version);
        Assert.Contains(files.Items, row => row.Catalog?.ItemType == "folder_reference");
        files.Selected = files.Items.Single(row => row.Catalog?.ItemType == "file_reference");
        var id = files.Selected.Link.TargetObjectId;
        files.BeginInput(rename: true);
        files.Input = "Договор";
        await files.SubmitCommand.ExecuteAsync();
        Assert.Equal("Договор", store.CatalogItem(id)!.Name);
        File.Move(path, moved);
        files.BeginInput(relocate: true);
        files.Input = moved;
        await files.SubmitCommand.ExecuteAsync();
        Assert.Equal(moved, store.PersonalLocation(id)!.RawPath);
        await files.RemoveCommand.ExecuteAsync(files.Selected);
        Assert.Single(files.Items);
        Assert.Equal("original", File.ReadAllText(moved));
        Assert.Equal(2, store.Catalog().Count);
        Assert.Equal(vm.SelectedProject.Version, store.Projects().Single(p => p.Id == project.Id).Version);
    }

    [Fact]
    public async System.Threading.Tasks.Task ProjectLinks_WebsitesAreValidatedDeduplicatedAndSurviveRestart()
    {
        const string address = "https://example.org/data?a=1";
        using (var store = Open())
        {
            store.SaveProject(new(Guid.Empty, 0, "A", null, DesktopProjectStatus.Active, null, null));
            using var vm = new PersonalPlanningViewModel(store);
            var files = vm.ProjectFiles;
            foreach (var invalid in new[] { "file:///C:/file", "javascript:alert(1)", "https://user:secret@example.org", "ftp://example.org" })
            {
                files.BeginInput();
                files.Input = invalid;
                await files.SubmitCommand.ExecuteAsync();
                Assert.Empty(files.Items);
            }
            for (var n = 0; n < 2; n++)
            {
                files.BeginInput();
                files.Input = address;
                await files.SubmitCommand.ExecuteAsync();
                Assert.Equal(address, Assert.Single(files.Items).Website);
            }
            var second = store.SaveProject(new(Guid.Empty, 0, "B", null, DesktopProjectStatus.Active, null, null));
            vm.Refresh();
            vm.SelectedProject = second;
            Assert.Empty(files.Items);
            Assert.Empty(files.Input);
        }
        using var reopened = Open();
        Assert.Equal(address, Assert.Single(reopened.Catalog()).WebUrl);
        Assert.Single(reopened.PersonalLinks(reopened.Projects().Single(p => p.Name == "A").Id).Items);
    }

    [Fact]
    public void Projects_CreateEditStatusLifecycleAndTaskRelationSurviveRestart()
    {
        PersonalProject project; DesktopTaskDto task;
        using (var store = Open())
        {
            project = store.SaveProject(new(Guid.Empty, 0, "Personal project", "Description", DesktopProjectStatus.Planning, new(2026, 10, 5), new(2026, 12, 1), DefaultTimeZone: "UTC", ColorCode: "#336699"));
            task = store.Create(new("Project task", DesktopTaskPriority.High, card: new() { ProjectId = project.Id }));
            project = store.SaveProject(project with { Name = "Edited", Status = DesktopProjectStatus.Active });
            Assert.Throws<PersonalVersionConflictException>(() => store.SaveProject(project with { Version = 1 }));
            Assert.Throws<ArgumentException>(() => store.Create(new("Unknown project", DesktopTaskPriority.Normal, card: new() { ProjectId = Guid.NewGuid() })));
        }
        using var reopened = Open();
        Assert.Equal(project, Assert.Single(reopened.Projects())); Assert.Equal(project.Id, reopened.Get(task.Id)!.Card!.ProjectId);
        var archived = reopened.SaveProject(project with { Lifecycle = "archived", Status = DesktopProjectStatus.Completed, ActualEndAt = _clock.GetUtcNow() });
        Assert.Equal(3, archived.Version); Assert.Empty(reopened.Get(task.Id)!.AssigneeIds);
        Assert.Throws<ArgumentException>(() => reopened.Create(new("Archived project", DesktopTaskPriority.Normal, card: new() { ProjectId = project.Id })));
        Assert.DoesNotContain(typeof(PersonalProject).GetProperties(), p => p.Name.Contains("User") || p.Name.Contains("Member") || p.Name.Contains("Owner"));
    }
    [Fact]
    public async System.Threading.Tasks.Task Calendar_AllDayTimedProjectUpdateAndOverlapSurviveRestart()
    {
        DesktopCalendarEvent saved; Guid taskId;
        using (var store = Open())
        {
            var project = store.SaveProject(new(Guid.Empty, 0, "Project", null, DesktopProjectStatus.Active, null, null));
            var client = new PersonalCalendarClient(store);
            var date = new DateOnly(2026, 10, 5); var start = _clock.Now.AddHours(1);
            var allDay = store.SaveEvent(null, null, new(project.Id, "All-day", "date only", date, true, null, null, "UTC"));
            saved = store.SaveEvent(null, null, new(project.Id, "Timed", "first", date, false, start, start.AddHours(1), "UTC"));
            saved = store.SaveEvent(saved.Id, saved.Version, new(project.Id, "Edited event", "second", date, false, start, start.AddHours(1), "UTC"));
            taskId = store.Create(new("Scheduled", DesktopTaskPriority.High, start.AddMinutes(30), card: new() { ProjectId = project.Id, PlannedDurationMinutes = 45 })).Id;
            var dateTask = store.Create(new("Date-only", DesktopTaskPriority.Normal, card: new() { ScheduledDate = date }));
            var page = Assert.IsType<DesktopCalendarResult<DesktopSchedulePage>.Succeeded>(await client.GetScheduleAsync(start.AddHours(-2), start.AddDays(1), "UTC", default)).Value;
            Assert.Equal(4, page.Items.Count); Assert.True(page.Items.Single(i => i.ObjectId == dateTask.Id).IsAllDay);
            Assert.True(page.Items.Single(i => i.ObjectId == allDay.Id).IsAllDay);
            Assert.Equal(DesktopConflictSeverity.Warning, Assert.Single(store.Conflicts(start.AddHours(-2), start.AddDays(1))).Severity);
            Assert.Throws<PersonalVersionConflictException>(() => store.SaveEvent(saved.Id, 1, new(null, "Stale", null, date, true, null, null, "UTC")));
            Assert.Throws<ArgumentException>(() => store.SaveEvent(null, null, new(null, "Corp attendee", null, date, true, null, null, "UTC", Attendees: [new(Guid.NewGuid(), true, "required", "pending", null)])));
        }
        using var reopened = Open(); Assert.Equal(JsonSerializer.Serialize(saved), JsonSerializer.Serialize(reopened.GetEvent(saved.Id)));
        Assert.Equal(saved.StartAtUtc!.Value.AddMinutes(30), reopened.Get(taskId)!.StartAtUtc);
        Assert.Equal(2, reopened.GetEvent(saved.Id)!.Version); Assert.Empty(reopened.GetEvent(saved.Id)!.Attendees);
    }

    [Fact]
    public async System.Threading.Tasks.Task CalendarEventTrashHidesThenRestoresTheSameEvent()
    {
        using var store = Open();
        var client = new PersonalCalendarClient(store);
        var saved = store.SaveEvent(null, null, new(null, "Встреча", "Описание", new DateOnly(2026, 10, 5), true, null, null, "UTC"));

        var receipt = Assert.IsType<DesktopCalendarResult<DesktopCalendarTrashReceipt>.Succeeded>(await client.TrashEventAsync(saved.Id, saved.Version, default)).Value;
        Assert.Null(store.GetEvent(saved.Id));
        Assert.DoesNotContain(store.Schedule(_clock.Now.AddDays(-30), _clock.Now.AddDays(30), "UTC"), item => item.ObjectId == saved.Id);

        var restored = Assert.IsType<DesktopCalendarResult<DesktopCalendarEvent>.Succeeded>(await client.RestoreTrashedEventAsync(receipt.Id, receipt.Version, default)).Value;
        Assert.Equal(saved.Id, restored.Id);
        Assert.Equal(receipt.Version + 1, restored.Version);
        Assert.Equal("Встреча", store.GetEvent(saved.Id)!.Title);
    }
    [Theory]
    [InlineData("daily")]
    [InlineData("workdays")]
    [InlineData("weekly")]
    [InlineData("monthly")]
    [InlineData("yearly")]
    public void EveryExistingFrequency_ReopenGenerateSameHorizonHasNoDuplicates(string frequency)
    {
        DesktopRecurrenceSeries series; string before; int count;
        using (var store = Open())
        {
            var definition = Definition(store, frequency);
            series = CreateSeries(store, definition);
            var expected = RecurrenceGenerator.GenerateDates(definition.ToRule(), definition.OccurrenceStartDate, definition.OccurrenceStartDate.AddDays(62));
            Assert.Equal(expected, Occurrences(store, series.Id).Select(o => o.LocalDate));
            count = store.List().Count; before = JsonSerializer.Serialize(store.List());
        }
        using var reopened = Open();
        var response = reopened.ExecuteRecurrence(new DesktopRecurrenceCommand.Generate(series.Id, series.Version, new(2026, 12, 6), Key()));
        Assert.Equal(0, response.GeneratedCount); Assert.Equal(count, reopened.List().Count); Assert.Equal(before, JsonSerializer.Serialize(reopened.List()));
        Assert.Equal(count, Occurrences(reopened, series.Id).Select(o => o.TaskId).Distinct().Count());
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecurringDateOnlyAndExactTime_PreserveLocalUtcShape(bool allDay)
    {
        Guid seriesId;
        using (var store = Open())
        {
            var series = CreateSeries(store, Definition(store, allDay: allDay) with { MaxOccurrences = 2 }); seriesId = series.Id;
            Assert.Equal(2, Occurrences(store, series.Id).Count);
        }
        using var reopened = Open();
        foreach (var occurrence in Occurrences(reopened, seriesId))
        {
            var task = reopened.Get(occurrence.TaskId)!;
            Assert.Equal(occurrence.LocalDate, task.Card!.ScheduledDate);
            if (allDay) { Assert.Null(task.StartAtUtc); Assert.Null(task.Card.StartTimeLocal); }
            else { Assert.Equal(new TimeOnly(9, 0), task.Card.StartTimeLocal); Assert.Equal(occurrence.LocalDate.ToDateTime(new(9, 0), DateTimeKind.Utc), task.StartAtUtc!.Value.UtcDateTime); }
        }
    }
    [Theory]
    [InlineData(3, 8, 2, 30, 7, 0, "shifted_forward")]
    [InlineData(11, 1, 1, 30, 5, 30, "earlier_offset")]
    public void RecurrenceDstGapAndOverlap_UseExistingPolicyPersistAdjustedLocalTime(int month, int day, int hour, int minute, int utcHour, int utcMinute, string adjustment)
    {
        var date = new DateOnly(2026, month, day); Guid taskId;
        using (var store = Open())
        {
            var definition = Definition(store) with { OccurrenceStartDate = date, LocalStartTime = new(hour, minute), TimeZone = "America/New_York", MaxOccurrences = 1 };
            var series = CreateSeries(store, definition); taskId = Assert.Single(Occurrences(store, series.Id)).TaskId;
            Assert.Equal(adjustment, RecurrenceService.PreviewDate(definition, date).DstAdjustment);
        }
        using var reopened = Open(); var task = reopened.Get(taskId)!;
        Assert.Equal(new DateTimeOffset(2026, month, day, utcHour, utcMinute, 0, TimeSpan.Zero), task.StartAtUtc);
        var local = TimeZoneInfo.ConvertTime(task.StartAtUtc!.Value, TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
        Assert.Equal(TimeOnly.FromDateTime(local.DateTime), task.Card!.StartTimeLocal);
        Assert.Equal(date, task.Card.ScheduledDate);
    }
    [Fact]
    public void ManualCalendarDstGapRejected_OverlapExplicitlyChoosesEarlierInstant()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var gap = new CalendarEventEditorViewModel(null, zone, personal: true) { Title = "Gap", Date = new(2026, 3, 8), StartTime = "02:30", EndTime = "03:30" };
        Assert.False(gap.TryBuild(zone, out _)); Assert.Contains("отсутствует", gap.ValidationMessage);
        var overlap = new CalendarEventEditorViewModel(null, zone, personal: true) { Title = "Overlap", Date = new(2026, 11, 1), StartTime = "01:30", EndTime = "02:30" };
        Assert.True(overlap.TryBuild(zone, out var command)); Assert.Equal(new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero), command.StartAtUtc);
        Assert.Throws<ArgumentException>(() => PersonalTimePolicy.ToUtc(new(2026, 3, 8, 2, 30, 0), zone));
        Assert.Equal(command.StartAtUtc, PersonalTimePolicy.ToUtc(new(2026, 11, 1, 1, 30, 0), zone));
        Assert.False(overlap.AllowAttendees);
        var card = new TaskCardContent { ScheduledDate = new(2026, 11, 1), StartTimeLocal = new(1, 30), ScheduleTimeZone = zone.Id };
        card.Validate(command.StartAtUtc, allowEarlierAmbiguousInstant: true);
        Assert.Throws<ArgumentException>(() => card.Validate(command.StartAtUtc));
        Assert.Throws<ArgumentException>(() => card.Validate(command.StartAtUtc!.Value.AddHours(1), allowEarlierAmbiguousInstant: true));
    }
    [Fact]
    public void UntilAndCount_EnforceExistingTerminationAndPauseResumeCancel()
    {
        using var store = Open();
        var until = CreateSeries(store, Definition(store) with { UntilDate = new(2026, 10, 7) }); Assert.Equal(3, Occurrences(store, until.Id).Count);
        var count = CreateSeries(store, Definition(store) with { MaxOccurrences = 2 }); Assert.Equal(2, Occurrences(store, count.Id).Count);
        var series = CreateSeries(store, Definition(store));
        var paused = store.ExecuteRecurrence(new DesktopRecurrenceCommand.SetStatus(series.Id, series.Version, "paused", Key())).Series!;
        Assert.Equal(0, store.ExecuteRecurrence(new DesktopRecurrenceCommand.Generate(paused.Id, paused.Version, new(2027, 1, 1), Key())).GeneratedCount);
        var resumed = store.ExecuteRecurrence(new DesktopRecurrenceCommand.SetStatus(paused.Id, paused.Version, "active", Key())).Series!;
        var generated = store.ExecuteRecurrence(new DesktopRecurrenceCommand.Generate(resumed.Id, resumed.Version, new(2027, 1, 1), Key())).Series!;
        Assert.True(Occurrences(store, generated.Id).Count > 63);
        var cancelled = store.ExecuteRecurrence(new DesktopRecurrenceCommand.SetStatus(generated.Id, generated.Version, "cancelled", Key())).Series!;
        Assert.All(Occurrences(store, cancelled.Id), o => Assert.Equal("cancelled", o.Status));
        Assert.Throws<ArgumentException>(() => store.ExecuteRecurrence(new DesktopRecurrenceCommand.SetStatus(cancelled.Id, cancelled.Version, "active", Key())));
    }
    [Theory]
    [InlineData(RecurrenceChangeScope.ThisOccurrence)]
    [InlineData(RecurrenceChangeScope.ThisAndFuture)]
    [InlineData(RecurrenceChangeScope.EntireSeries)]
    public void ScopedChanges_PreserveCompletedAndIndependentOverridesAcrossRestart(RecurrenceChangeScope scope)
    {
        Guid seriesId; long seriesVersion;
        using (var store = Open())
        {
            var series = CreateSeries(store, Definition(store) with { MaxOccurrences = 5 }); seriesId = series.Id;
            var occurrences = Occurrences(store, series.Id);
            store.Transition(new(occurrences[0].TaskId, 1, DesktopTaskStatus.Completed));
            store.Patch(new(occurrences[4].TaskId, 1, title: DesktopTaskField<string>.From("Manual change")));
            var target = occurrences[2];
            var response = store.ExecuteRecurrence(new DesktopRecurrenceCommand.Apply(series.Id, series.Version, target.LocalDate, target.TaskVersion, scope, "Scoped title", "high", 30, Key()));
            seriesVersion = response.Series!.Version;
            var after = Occurrences(store, seriesId);
            Assert.Equal("completed", after[0].Status); Assert.Equal("Manual change", after[4].Title);
            Assert.Equal("Scoped title", after[2].Title);
            Assert.Equal(scope == RecurrenceChangeScope.EntireSeries ? "Scoped title" : "Local recurring", after[1].Title);
            Assert.Equal(scope == RecurrenceChangeScope.ThisOccurrence ? "Local recurring" : "Scoped title", after[3].Title);
        }
        using var reopened = Open();
        var old = reopened.RecurrenceSeries().Single(s => s.Id == seriesId);
        reopened.ExecuteRecurrence(new DesktopRecurrenceCommand.Save(seriesId, seriesVersion, old.Definition with { Template = old.Definition.Template with { Title = "Rule edit" } }, Key()));
        var afterPatch = Occurrences(reopened, seriesId);
        Assert.Equal(scope == RecurrenceChangeScope.ThisOccurrence ? "Scoped title" : "Rule edit", afterPatch[2].Title);
        Assert.Equal("Manual change", afterPatch[4].Title); Assert.Equal("completed", afterPatch[0].Status);
    }
    [Theory]
    [InlineData("monthly", "2027-12-01", "2028-03-31", "2028-03")]
    [InlineData("yearly", "2028-02-01", "2029-02-28", "2029-02")]
    public void MonthOnlyRecurrenceCopiesCleanInstructionsAndActiveCatalogLinksOnReopen(
        string frequency, string anchor, string through, string nextMonth)
    {
        var start = DateOnly.ParseExact(anchor, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var horizon = DateOnly.ParseExact(through, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        DesktopRecurrenceCommand.Save request;
        DesktopRecurrenceSeries series;
        Guid sourceId, folderId, missingId, firstStep;
        int sourceVersion;
        var steps = new[] { "Check the list", "Open the folder" };
        using (var store = Open())
        {
            var source = store.Create(new("Source", DesktopTaskPriority.Normal, card: new()
            {
                Description = "Follow the monthly instructions",
                PlanningMonth = "2027-12"
            }));
            sourceId = source.Id;
            foreach (var step in steps) source = store.WriteChecklist(source.Id, source.Version, null, step, null, false);
            firstStep = store.Checklist(source.Id)[0].Id;
            source = store.WriteChecklist(source.Id, source.Version, firstStep, null, true, false);
            var folder = store.CreateCatalog("Unavailable on disk", "folder_reference", null);
            var missing = store.CreateCatalog("Will be removed", "file_reference", null);
            folderId = folder.Id;
            missingId = missing.Id;
            store.AddPersonalLink(source.Id, source.Version, folderId, "task_file");
            store.AddPersonalLink(source.Id, source.Version + 1, missingId, "task_file");
            sourceVersion = checked((int)store.Get(sourceId)!.Version);

            var definition = Definition(store, frequency, allDay: true) with
            {
                MonthOnly = true,
                MonthDays = [1],
                MonthOfYear = frequency == "yearly" ? start.Month : null,
                OccurrenceStartDate = start,
                SourceTaskId = sourceId,
                Template = new() { Title = "Local recurring", AuthorUserId = store.LocalActorId }
            };
            request = new(null, null, definition, Key());
            series = store.ExecuteRecurrence(request).Series!;
            var generated = Occurrences(store, series.Id);
            Assert.Equal(frequency == "monthly" ? 3 : 1, generated.Count);
            var uniqueSteps = store.Checklist(sourceId).Select(step => step.Id).ToHashSet();
            foreach (var occurrence in generated)
            {
                Assert.False(occurrence.Skipped);
                CheckOccurrence(store, occurrence);
                Assert.All(store.Checklist(occurrence.TaskId), step => Assert.True(uniqueSteps.Add(step.Id)));
                Assert.Equal(2, store.TaskDocuments(occurrence.TaskId).Count);
            }
            var historical = generated[0];
            store.Transition(new(historical.TaskId, historical.TaskVersion, DesktopTaskStatus.Completed));
            if (frequency == "monthly")
            {
                var exception = generated[2];
                series = store.ExecuteRecurrence(new DesktopRecurrenceCommand.Apply(series.Id, series.Version, exception.LocalDate, (int)exception.TaskVersion,
                    RecurrenceChangeScope.ThisOccurrence, "Exception", "normal", null, Key())).Series!;
                var future = generated[1];
                series = store.ExecuteRecurrence(new DesktopRecurrenceCommand.Apply(series.Id, series.Version, future.LocalDate, (int)future.TaskVersion,
                    RecurrenceChangeScope.ThisAndFuture, "After January", "normal", null, Key())).Series!;
            }
            store.ChangeWorkspaceLifecycle(missing.Id, missing.Version, "archive");
        }

        using (var store = Open())
        {
            Assert.Equal(series.Id, store.ExecuteRecurrence(request).Series!.Id);
            var generate = new DesktopRecurrenceCommand.Generate(series.Id, series.Version, horizon, Key());
            Assert.Equal(1, store.ExecuteRecurrence(generate).GeneratedCount);
            Assert.Equal(1, store.ExecuteRecurrence(generate).GeneratedCount);
            var generated = Occurrences(store, series.Id);
            Assert.Equal(generated.Count, generated.Select(o => o.TaskId).Distinct().Count());
            Assert.Equal(frequency == "monthly" ? 4 : 2, generated.Count);
            Assert.Equal("completed", generated[0].Status);
            var latest = generated[^1];
            CheckOccurrence(store, latest);
            Assert.Equal(nextMonth, store.Get(latest.TaskId)!.Card!.PlanningMonth);
            Assert.Equal(folderId, Assert.Single(store.TaskDocuments(latest.TaskId)).TargetId);
            if (frequency == "monthly")
            {
                Assert.Equal("Exception", generated[2].Title);
                Assert.Equal("After January", latest.Title);
            }
            Assert.Empty(store.Reminders());
            Assert.Equal(sourceVersion, store.Get(sourceId)!.Version);
            Assert.Equal(firstStep, store.Checklist(sourceId)[0].Id);
            Assert.True(store.Checklist(sourceId)[0].Completed);
        }

        void CheckOccurrence(PersonalTaskStore store, RecurrenceOccurrenceDetails occurrence)
        {
            var item = store.Get(occurrence.TaskId)!;
            Assert.NotEqual(sourceId, item.Id);
            Assert.Equal("Follow the monthly instructions", item.Card!.Description);
            Assert.Equal(occurrence.LocalDate.ToString("yyyy-MM"), item.Card.PlanningMonth);
            Assert.Null(item.Card.ScheduledDate);
            Assert.Null(item.Card.DeadlineDate);
            Assert.Null(item.Card.DeadlineReminderOffsetMinutes);
            Assert.Null(item.StartAtUtc);
            Assert.Null(item.DeadlineAtUtc);
            var checklist = store.Checklist(item.Id);
            Assert.Equal(steps, checklist.Select(step => step.Text));
            Assert.All(checklist, step => Assert.False(step.Completed));
        }
    }

    [Fact]
    public void DatedRecurrenceFromTaskKeepsItsDeadlineAndManagedReminder()
    {
        using var store = Open();
        var source = store.Create(new("Dated source", DesktopTaskPriority.Normal,
            deadlineAtUtc: new DateTimeOffset(2028, 2, 29, 10, 0, 0, TimeSpan.Zero),
            card: new() { DeadlineReminderOffsetMinutes = 2880 }));
        var definition = Definition(store, "yearly") with
        {
            SourceTaskId = source.Id,
            MonthOfYear = 2,
            MonthDays = [29],
            OccurrenceStartDate = new(2028, 2, 29)
        };
        var series = CreateSeries(store, definition);
        var item = store.Get(Assert.Single(Occurrences(store, series.Id)).TaskId)!;
        Assert.Equal("2028-02", item.Card!.PlanningMonth);
        Assert.Equal(new DateOnly(2028, 2, 29), item.Card.ScheduledDate);
        Assert.Equal(2880, item.Card.DeadlineReminderOffsetMinutes);
        Assert.Equal(new DateTimeOffset(2028, 2, 29, 9, 45, 0, TimeSpan.Zero), item.DeadlineAtUtc);
        Assert.Equal(item.DeadlineAtUtc!.Value.AddDays(-2), Assert.Single(store.Reminders(), r => r.TargetId == item.Id).DueAt);
    }

    [Fact]
    public void MonthOnlyRecurrenceRollsBackStepsAndLinksAndCanRetryTheSameCommand()
    {
        DesktopRecurrenceCommand.Save request;
        Guid sourceId;
        using (var store = Open())
        {
            var source = store.Create(new("Rollback", DesktopTaskPriority.Normal));
            sourceId = source.Id;
            source = store.WriteChecklist(source.Id, source.Version, null, "Step", null, false);
            var folder = store.CreateCatalog("Folder", "folder_reference", null);
            store.AddPersonalLink(source.Id, source.Version, folder.Id, "task_file");
            request = new(null, null, Definition(store, "monthly", allDay: true) with
            {
                SourceTaskId = sourceId,
                MonthOnly = true,
                MonthDays = [1],
                OccurrenceStartDate = new(2026, 12, 1)
            }, Key());
        }

        Sql("CREATE TRIGGER fail_r4 BEFORE INSERT ON personal_occurrences BEGIN SELECT RAISE(ABORT,'test'); END;");
        using (var store = Open())
        {
            Assert.Throws<SqliteException>(() => store.ExecuteRecurrence(request));
            Assert.Empty(store.RecurrenceSeries());
            Assert.Equal(sourceId, Assert.Single(store.List()).Id);
            Assert.Single(store.Checklist(sourceId));
            Assert.Single(store.TaskDocuments(sourceId));
        }

        Sql("DROP TRIGGER fail_r4;");
        using var reopened = Open();
        var result = reopened.ExecuteRecurrence(request);
        Assert.Equal(3, result.GeneratedCount);
        Assert.All(Occurrences(reopened, result.Series!.Id), item =>
        {
            Assert.Single(reopened.Checklist(item.TaskId));
            Assert.Single(reopened.TaskDocuments(item.TaskId));
        });
    }

    [Fact]
    public void RecurrenceCommandReplayAndSqlFailure_AreAtomicAcrossReopen()
    {
        DesktopRecurrenceCommand.Save request; int taskCount;
        using (var store = Open())
        {
            request = new(null, null, Definition(store), Key()); var reply = store.ExecuteRecurrence(request); taskCount = store.List().Count;
            Assert.Equal(reply.Series!.Id, store.ExecuteRecurrence(request).Series!.Id);
        }
        using (var store = Open())
        {
            Assert.Equal(taskCount, store.List().Count); Assert.Single(store.RecurrenceSeries());
            Assert.Equal(taskCount, store.ExecuteRecurrence(request).GeneratedCount);
            Assert.Throws<ArgumentException>(() => store.ExecuteRecurrence(request with { Definition = request.Definition with { Template = request.Definition.Template with { Title = "Different" } } }));
        }
        Sql("CREATE TRIGGER fail_occurrence BEFORE INSERT ON personal_occurrences BEGIN SELECT RAISE(ABORT,'test'); END;");
        using var reopened = Open(); Assert.Throws<SqliteException>(() => CreateSeries(reopened, Definition(reopened)));
        Assert.Equal(taskCount, reopened.List().Count); Assert.Single(reopened.RecurrenceSeries());
    }
    [Fact]
    public void Reminders_PendingDueSleepResumeRestartAndPresentationDedupe()
    {
        Guid reminderId, taskId; DateTimeOffset due;
        using (var store = Open())
        {
            due = _clock.Now.AddHours(2); var task = store.Create(new("Reminder task", DesktopTaskPriority.Normal, due)); taskId = task.Id;
            var r = store.AddReminder(task.Id, DesktopScheduleItemType.Task, ReminderTriggerType.AtStart); reminderId = r.Id;
            Assert.Equal("pending", r.State); Assert.Equal(0, store.ReconcileReminders()); Assert.Empty(store.Notifications());
        }
        _clock.Now = due.AddHours(3); // deterministic sleep/wake and missed startup
        using (var reopened = Open())
        {
            var scheduler = new PersonalPlanningScheduler(reopened, _clock); Assert.Equal(1, scheduler.RunPass());
            Assert.Equal("delivered", Assert.Single(reopened.Reminders()).State);
            var n = Assert.Single(reopened.Notifications()); Assert.Equal(taskId, n.TargetId); Assert.Equal(due, n.DueAt);
            Assert.Equal(ReminderOccurrenceKey.From(reminderId, due).Value, n.DedupeKey); Assert.NotNull(reopened.Reminders()[0].LastDelivery);
            Assert.Single(reopened.ClaimPresentations()); Assert.Empty(reopened.ClaimPresentations());
            Assert.Equal(0, scheduler.RunPass());
        }
        using var again = Open(); Assert.Equal(0, again.ReconcileReminders()); Assert.Single(again.Notifications()); Assert.Empty(again.ClaimPresentations());
        Assert.Equal("claimed", again.Notifications()[0].PresentationState); // interruption after claim cannot repeat a Windows popup
    }
    [Fact]
    public void SnoozePersistsNewOccurrenceUsesDefaultAndCannotDuplicate()
    {
        Guid id; Guid next;
        using (var store = Open())
        {
            var prefs = store.WorkspaceNotificationPreferences();
            store.SaveWorkspaceNotifications(prefs with { DefaultSnoozeMinutes = 30 });
            var task = store.Create(new("Snooze task", DesktopTaskPriority.Normal, _clock.Now));
            store.AddReminder(task.Id, DesktopScheduleItemType.Task, ReminderTriggerType.AtStart);
            Assert.Equal(1, store.ReconcileReminders()); id = Assert.Single(store.Notifications()).Id;
            var snoozed = store.SnoozeNotification(id); next = snoozed.Id;
            Assert.Equal(_clock.Now.AddMinutes(30), snoozed.DueAt); Assert.True(store.Notifications()[0].IsRead);
            Assert.Throws<ArgumentException>(() => store.SnoozeNotification(id));
            Assert.Equal(2, store.Reminders().Count); Assert.Equal(0, store.ReconcileReminders());
        }
        _clock.Now = _clock.Now.AddMinutes(30);
        using var reopened = Open(); Assert.Equal(1, reopened.ReconcileReminders());
        Assert.Equal(2, reopened.Notifications().Count); Assert.Equal(next, reopened.Notifications().First(n => n.Id != id).ReminderId);
        Assert.Equal(0, reopened.ReconcileReminders());
        reopened.MarkAllPersonalNotificationsRead(); Assert.All(reopened.Notifications(), n => Assert.True(n.IsRead));
    }
    [Fact]
    public void PersonalPopupDefersAndRetriesButCannotSnoozeCancelledTarget()
    {
        using var store = Open();
        var task = store.Create(new("Target", DesktopTaskPriority.Normal, _clock.Now));
        store.AddReminder(task.Id, DesktopScheduleItemType.Task, ReminderTriggerType.AtStart); store.ReconcileReminders();
        store.SaveWorkspaceNotifications(store.WorkspaceNotificationPreferences() with { DesktopEnabled = false });
        Assert.Empty(store.ClaimPresentations()); Assert.Equal("pending", Assert.Single(store.Notifications()).PresentationState);
        store.SaveWorkspaceNotifications(store.WorkspaceNotificationPreferences() with { DesktopEnabled = true });
        var notification = Assert.Single(store.ClaimPresentations()); store.CompletePresentation(notification.Id, false);
        Assert.Equal("pending", Assert.Single(store.Notifications()).PresentationState);
        Assert.Single(store.ClaimPresentations()); store.CompletePresentation(notification.Id, true); Assert.Empty(store.ClaimPresentations());
        store.Transition(new(task.Id, 1, DesktopTaskStatus.Cancelled));
        Assert.Throws<ArgumentException>(() => store.SnoozeNotification(notification.Id)); Assert.Single(store.Reminders());
    }
    [Fact]
    public void ReminderRecalculationAndTerminalTargets_DoNotDeliverStaleNotifications()
    {
        using var store = Open(); var start = _clock.Now.AddHours(1);
        var task = store.Create(new("Move", DesktopTaskPriority.Normal, start));
        store.AddReminder(task.Id, DesktopScheduleItemType.Task, ReminderTriggerType.BeforeStart, 15);
        store.Patch(new(task.Id, 1, startAtUtc: DesktopTaskField<DateTimeOffset?>.From(start.AddHours(2))));
        _clock.Now = start; Assert.Equal(0, store.ReconcileReminders()); Assert.Equal(start.AddHours(2).AddMinutes(-15), store.Reminders()[0].DueAt);
        store.Transition(new(task.Id, 2, DesktopTaskStatus.Cancelled)); _clock.Now = start.AddHours(4);
        Assert.Equal(0, store.ReconcileReminders()); Assert.Equal("expired", store.Reminders()[0].State); Assert.Empty(store.Notifications());
        var dateOnly = store.Create(new("Date", DesktopTaskPriority.Normal, card: new() { ScheduledDate = new(2026, 10, 5) }));
        Assert.Throws<ArgumentException>(() => store.AddReminder(dateOnly.Id, DesktopScheduleItemType.Task, ReminderTriggerType.AtStart));
        store.AddReminder(dateOnly.Id, DesktopScheduleItemType.Task, ReminderTriggerType.Absolute, absolute: _clock.Now);
        Assert.Equal(1, store.ReconcileReminders());
    }
    [Fact]
    public void ReminderPersistedDueAndDeliveryFailure_RecoveryIsAtomic()
    {
        using (var store = Open())
        {
            var e = store.SaveEvent(null, null, new(null, "Event reminder", null, new(2026, 10, 5), false, _clock.Now, _clock.Now.AddHours(1), "UTC"));
            store.AddReminder(e.Id, DesktopScheduleItemType.CalendarEvent, ReminderTriggerType.AtStart);
        }
        Sql("UPDATE personal_reminders SET state='due'; CREATE TRIGGER fail_notification BEFORE INSERT ON personal_notifications BEGIN SELECT RAISE(ABORT,'test'); END;");
        using (var store = Open()) { Assert.Throws<SqliteException>(() => store.ReconcileReminders()); Assert.Equal("due", store.Reminders()[0].State); Assert.Empty(store.Notifications()); }
        Sql("DROP TRIGGER fail_notification;");
        using var reopened = Open(); Assert.Equal(1, reopened.ReconcileReminders()); Assert.Equal(0, reopened.ReconcileReminders()); Assert.Single(reopened.Notifications());
    }
    [Fact]
    public void V2Migration_PreservesTaskChecklistAndRejectsFailureWithoutReset()
    {
        DesktopTaskDto original;
        using (var store = Open()) { original = store.Create(new("Previous stage", DesktopTaskPriority.Normal)); store.WriteChecklist(original.Id, 1, null, "Keep checklist", null, false); }
        Sql(RemovePlanningSchema + " PRAGMA user_version=2;");
        using (var upgraded = Open()) { Assert.Equal(original.Title, upgraded.Get(original.Id)!.Title); Assert.Single(upgraded.Checklist(original.Id)); Assert.Empty(upgraded.Projects()); }
        Sql(RemovePlanningSchema + " PRAGMA user_version=2; CREATE TABLE personal_events(id TEXT);");
        var before = File.ReadAllBytes(Paths.DatabasePath); Assert.Throws<InvalidDataException>(() => Open()); Assert.Equal(before, File.ReadAllBytes(Paths.DatabasePath));
    }
    [Fact]
    public async System.Threading.Tasks.Task ModeSwitchDrafts_SaveAllLocalModulesAndCancelPreservesDrafts()
    {
        using (var model = new PersonalApplicationModel(_root, _clock))
        {
            await model.Planning!.NewProjectCommand.ExecuteAsync(); model.Planning.ProjectName = "Guard project";
            await model.Tasks!.NewCommand.ExecuteAsync(); model.Tasks.Editor!.Title = "Guard task";
            await model.Calendar!.ActivateAsync(); await model.Calendar.NewEventCommand.ExecuteAsync();
            model.Calendar.Editor!.Title = "Guard event"; model.Calendar.Editor.Date = new(2026, 10, 5); model.Calendar.Editor.IsAllDay = true;
            await model.Calendar.Recurrence!.OpenCommand.ExecuteAsync(); model.Calendar.Recurrence.Editor.Title = "Guard series"; model.Calendar.Recurrence.Editor.StartDate = new(2026, 10, 5);
            Assert.False(await ModeSwitchGuard.PrepareAsync(model.InspectDrafts(), () => !model.IsBusy, (_, _) => ModeSwitchDecision.Cancel));
            Assert.NotNull(model.Tasks.Editor); Assert.NotNull(model.Calendar.Editor); Assert.True(model.Planning.IsProjectEditing);
            Assert.True(await ModeSwitchGuard.PrepareAsync(model.InspectDrafts(), () => !model.IsBusy, (_, canSave) => canSave ? ModeSwitchDecision.Save : ModeSwitchDecision.Cancel));
            Assert.Null(model.Tasks.Editor); Assert.Null(model.Calendar.Editor); Assert.False(model.Planning.IsProjectEditing);
        }
        using var reopened = Open(); Assert.Single(reopened.Projects()); Assert.Single(reopened.Events()); Assert.Single(reopened.RecurrenceSeries());
        Assert.Contains(reopened.List(), t => t.Title == "Guard task");
    }
    [Fact]
    public async System.Threading.Tasks.Task OfflineWorkflowThroughPersonalContext_HasZeroCorporateRequestsAndNoDuplicateRecords()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        Directory.CreateDirectory(_root);
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var settings = $"{{\"version\":1,\"baseUrl\":\"https://127.0.0.1:{endpoint.Port}/\"}}";
        File.WriteAllText(Path.Combine(_root, "server-settings.json"), settings);
        Guid seriesId; string before;
        try
        {
            using (var model = new PersonalApplicationModel(_root, _clock))
            {
                var planning = model.Planning!; await planning.NewProjectCommand.ExecuteAsync(); planning.ProjectName = "Offline"; await planning.SaveProjectCommand.ExecuteAsync();
                await model.Tasks!.NewCommand.ExecuteAsync(); model.Tasks.Editor!.Title = "Offline task";
                model.Tasks.Editor.Card.Project = model.Tasks.Editor.Card.Projects.Single(p => p.Id == planning.Projects[0].Id);
                model.Tasks.Editor.StartText = _clock.Now.AddHours(1).ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("ru-RU"));
                await model.Tasks.SaveCommand.ExecuteAsync(); Assert.Null(model.Tasks.Editor);
                await model.Calendar!.ActivateAsync(); await model.Calendar.NewEventCommand.ExecuteAsync();
                model.Calendar.Editor!.Title = "Offline event"; model.Calendar.Editor.Date = new(2026, 10, 5); model.Calendar.Editor.IsAllDay = true;
                await model.Calendar.SaveEventCommand.ExecuteAsync(); Assert.Null(model.Calendar.Editor);
                await model.Calendar.Recurrence!.OpenCommand.ExecuteAsync(); model.Calendar.Recurrence.Editor.Title = "Offline series";
                model.Calendar.Recurrence.Editor.Frequency = "daily"; model.Calendar.Recurrence.Editor.StartDate = new(2026, 10, 5); model.Calendar.Recurrence.Editor.Termination = "count"; model.Calendar.Recurrence.Editor.Count = "65";
                await model.Calendar.Recurrence.SaveCommand.ExecuteAsync(); seriesId = Assert.Single(model.Calendar.Recurrence.Series).Id;
                planning.Refresh(); planning.Target = planning.Targets.Single(t => t.Title == "Offline task"); planning.Trigger = planning.Triggers.Single(t => t.Type == ReminderTriggerType.AtStart);
                await planning.AddReminderCommand.ExecuteAsync(); Assert.Single(planning.Reminders.Where(r => r.Source.ManagedSource is null));
                before = JsonSerializer.Serialize(planning.Projects);
            }
            using (var store = Open())
            {
                Assert.Equal(before, JsonSerializer.Serialize(store.Projects())); Assert.Single(store.Events());
                var series = store.RecurrenceSeries().Single(s => s.Id == seriesId);
                var generated = store.ExecuteRecurrence(new DesktopRecurrenceCommand.Generate(series.Id, series.Version, new(2026, 12, 7), Key())); Assert.Equal(1, generated.GeneratedCount);
                Assert.Equal(0, store.ExecuteRecurrence(new DesktopRecurrenceCommand.Generate(series.Id, generated.Series!.Version, new(2026, 12, 7), Key())).GeneratedCount);
                _clock.Now = _clock.Now.AddHours(2); Assert.Equal(1, store.ReconcileReminders());
            }
            using var reopened = Open(); Assert.Equal(0, reopened.ReconcileReminders()); Assert.Single(reopened.Notifications()); Assert.False(listener.Pending());
            Assert.False(File.Exists(Path.Combine(_root, "credentials.bin")));
            Assert.Equal(settings, File.ReadAllText(Path.Combine(_root, "server-settings.json")));
        }
        finally { listener.Stop(); }
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
