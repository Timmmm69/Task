using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using Task.Desktop.Calendar;
using Task.Desktop.TaskApi;
using Task.Domain.Recurrence;
using Task.Desktop.Infrastructure;
using Task.Desktop.Modes;
using Task.Desktop.Personal;
using Task.Desktop.Tests.TaskScreen;
using Task.Desktop.ViewModels;
using Task.Desktop.Views;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.Tests.Calendar;

public sealed partial class CalendarEmployeePickerTests
{
    // Run in an isolated testhost, as each WPF process supports just one Application.
    [Fact]
    public async AsyncTask RangeAndRepeatScreens()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TASK_RANGE_PROBE"))) return;
        var done = new TaskCompletionSource(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var app = new App();
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            app.Dispatcher.BeginInvoke(async () =>
            {
                var data = Path.Combine(Path.GetTempPath(), "task-period-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var day = new DateOnly(2026, 12, 14);
                    var client = new ActionTasksClient(ActionTasksClient.Source("Проверка"));
                    using var tasks = new TasksViewModel(client, ["Task.Read", "Task.Create", "Task.Update"]);
                    await using var preferences = new ViewStateStore(data, "server/org", Guid.NewGuid(), "device");
                    await preferences.Ready;
                    using var shell = new MainWindowViewModel(new Uri("https://fixture.invalid"), null, tasks, viewState: preferences);
                    shell.SelectedSection = shell.Sections.Single(s => s.Route == "tasks");
                    await tasks.ActivateAsync();
                    var window = new MainWindow(shell) { ShowInTaskbar = false, Width = 1280, Height = 930 };
                    window.Show(); Pump();
                    await tasks.NewTaskCommand.ExecuteAsync();
                    Capture(window, tasks.Editor!, "corporate");
                    window.CloseAfterModeSwitch();
                    using var model = new PersonalApplicationModel(data);
                    await using var saved = new ViewStateStore(data, "personal", model.Store.LocalActorId, "display");
                    await saved.Ready;
                    var personal = new PersonalWindow(model, false, saved) { ShowInTaskbar = false, Width = 1280, Height = 930 };
                    personal.Show(); Pump();
                    var personalShell = (PersonalShellViewModel)personal.DataContext;
                    personalShell.SelectedSection = personalShell.Sections.Single(s => s.Route == "tasks");
                    Pump();
                    await model.Tasks!.NewCommand.ExecuteAsync();
                    Capture(personal, model.Tasks.Editor!, "personal");
                    personal.CloseForContextTransition();
                    foreach (var mode in new[] { "personal", "corporate" })
                    {
                        using var store = new PersonalTaskStore(new PersonalDataPaths(Path.Combine(data, mode, "bars")));
                        var report = store.Create(new("Подготовить отчёт", DesktopTaskPriority.Normal,
                            card: new() { ScheduledDate = day, ScheduledEndDate = day.AddDays(4) }));
                        var contract = store.Create(new("Согласовать договор", DesktopTaskPriority.Normal,
                            card: new() { ScheduledDate = day.AddDays(4), ScheduledEndDate = day.AddDays(9) }));
                        var calendarClient = new Client
                        {
                            Schedule =
                            [
                                new(report.Id, DesktopScheduleItemType.Task, "Подготовить отчёт", day, null, null,
                                    true, null, "new", null, ScheduledEndDate: day.AddDays(4)),
                                new(contract.Id, DesktopScheduleItemType.Task, "Согласовать договор", day.AddDays(4), null, null,
                                    true, null, "new", null, ScheduledEndDate: day.AddDays(9))
                            ]
                        };
                        using var vm = new CalendarViewModel(calendarClient, [.. Grants, "Task.Update"], TimeZoneInfo.Utc, day.ToDateTime(default),
                            clock: () => new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero), personal: mode == "personal");
                        vm.AgendaTasks = new PersonalTasksClient(store);
                        await vm.ActivateAsync();
                        var view = new CalendarView { DataContext = vm };
                        var host = new Window { Content = view, Width = 1190, Height = 915, ShowInTaskbar = false };
                        host.Show(); Pump();
                        await vm.MonthModeCommand.ExecuteAsync(); Pump();
                        Assert.Equal(3, vm.RangeWeeks.SelectMany(w => w.Bars).Count());
                        SaveFrame(view, mode + "-month.png");
                        var move = Descendants<Thumb>(view).First(x => x.Tag == null && x.IsVisible &&
                            x.DataContext is CalendarRangeBar bar && bar.Item.Id == report.Id);
                        var width = ((Grid)move.Parent).ActualWidth;
                        move.RaiseEvent(new DragCompletedEventArgs((width + 4) / 5, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                        for (int n = 0; n < 100 && (store.Get(report.Id)!.Version == 1 || vm.IsBusy); n++)
                            await AsyncTask.Delay(20);
                        Pump();
                        Assert.True(store.Get(report.Id)!.Version > 1, vm.AgendaActionMessage);
                        Assert.Equal(day.AddDays(1), store.Get(report.Id)!.Card!.ScheduledDate);
                        Assert.Equal(day.AddDays(5), store.Get(report.Id)!.Card!.ScheduledEndDate);
                        var key = Descendants<Button>(view).First(x => x.IsVisible &&
                            x.DataContext is CalendarRangeBar bar && bar.Item.Id == contract.Id);
                        key.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(key), Environment.TickCount, Key.Left)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                        for (int n = 0; n < 100 && (store.Get(contract.Id)!.Version == 1 || vm.IsBusy); n++)
                            await AsyncTask.Delay(20);
                        Pump();
                        Assert.True(store.Get(contract.Id)!.Version > 1, vm.AgendaActionMessage);
                        Assert.Equal(day.AddDays(3), store.Get(contract.Id)!.Card!.ScheduledDate);
                        Assert.Equal(day.AddDays(8), store.Get(contract.Id)!.Card!.ScheduledEndDate);
                        _ = app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                        {
                            var dialog = app.Windows.OfType<Window>().Single(x => x.Title == "Изменить задачу");
                            var choice = Descendants<Button>(dialog).Single(b => Equals(b.Content, "Этот и следующие"));
                            SaveFrame((FrameworkElement)dialog.Content, mode + "-scope.png");
                            choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        });
                        Assert.Equal(RecurrenceChangeScope.ThisAndFuture, SeriesScope.Ask("Изменить задачу"));
                        await vm.NewEventCommand.ExecuteAsync(new CalendarDraftPosition(day, TimeZoneInfo.Utc));
                        vm.Editor!.Title = "Еженедельная встреча";
                        vm.Editor.Date = day.ToDateTime(default);
                        vm.Editor.Repeat.Index = 7;
                        vm.Editor.Repeat.Days[2].Selected = true;
                        vm.Editor.Repeat.Termination = 2;
                        Pump();
                        var repeat = Descendants<RepeatPicker>(view).First(x => x.IsVisible);
                        repeat.BringIntoView(); Pump();
                        Assert.True(vm.Editor.TryBuild(TimeZoneInfo.Utc, out var command));
                        Assert.Equal(new[] { 1, 3 }, command.Repeat!.Pattern!.Weekdays);
                        SaveFrame(view, mode + "-event.png");
                        host.Close();
                    }
                    done.SetResult();
                }
                catch (Exception e) { done.SetException(e); }
                finally { app.Shutdown(); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(55));
    }

    private static void Capture(Window window, TaskEditorViewModel editor, string mode)
    {
        editor.Title = "Подготовить отчёт";
        editor.Card.Date = "14.12.2026";
        editor.Card.EndDate = "18.12.2026";
        editor.DeadlineText = "21.12.2026";
        editor.Repeat.Index = 4;
        Pump();
        var picker = Descendants<TaskDayPicker>(window).First(p => p.IsVisible);
        Descendants<Expander>(picker).Single().IsExpanded = true;
        Pump();
        picker.BringIntoView(); Pump();
        var calendar = Descendants<System.Windows.Controls.Calendar>(picker).Single();
        void ClickDay(int day)
        {
            var button = Descendants<CalendarDayButton>(calendar).Single(b => b.DataContext is DateTime date && date == new DateTime(2026, 12, day));
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Mouse.PreviewMouseDownEvent, Source = button });
            Pump();
        }
        ClickDay(14);
        Assert.Equal("", editor.Card.EndDate);
        ClickDay(18);
        Assert.Equal("18.12.2026", editor.Card.EndDate);
        Assert.Equal(5, calendar.SelectedDates.Count);
        SaveFrame((FrameworkElement)window.Content, mode + "-range.png");
        Descendants<Expander>(picker).Single().IsExpanded = false;
        var repeat = Descendants<RepeatPicker>(window).First(x => x.IsVisible);
        repeat.BringIntoView(); Pump();
        Assert.Equal(4, Descendants<ComboBox>(repeat).First().SelectedIndex);
        SaveFrame((FrameworkElement)window.Content, mode + "-task.png");
    }
}
