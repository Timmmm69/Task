using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Task.Desktop.ViewModels;
using Task.Desktop.Views;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.Tests.Work;

[Collection("Employee picker native WPF")]
public sealed class SearchFiltersWindowsTests
{
    [Fact]
    public async AsyncTask NativeSearchPanelBindsFiltersSupportsKeyboardAndClearsForbiddenChoices()
    {
        if (Environment.GetEnvironmentVariable("TASK_SEARCH_FILTER_PROBE") != "1")
        {
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("vstest"); start.ArgumentList.Add(typeof(SearchFiltersWindowsTests).Assembly.Location);
            start.ArgumentList.Add("/TestCaseFilter:FullyQualifiedName=" + typeof(SearchFiltersWindowsTests).FullName + "." + nameof(NativeSearchPanelBindsFiltersSupportsKeyboardAndClearsForbiddenChoices));
            start.Environment["TASK_SEARCH_FILTER_PROBE"] = "1";
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEndAsync(); var error = child.StandardError.ReadToEndAsync();
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(55)); Assert.True(child.ExitCode == 0, await output + await error); }
            finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
            return;
        }
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Task.Desktop;component/Resources/Theme.xaml", UriKind.Relative) });
            app.Resources["Task.BooleanToVisibilityConverter"] = new BooleanToVisibilityConverter();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            app.Dispatcher.BeginInvoke(async () =>
            {
                Window? window = null;
                try
                {
                    using var hub = new WorkHubViewModel(new WorkHubViewModelTests.FakeClient(), ["Search.Use", "Project.Read"], searchProjects: new SearchProjects());
                    hub.Activate(WorkHubArea.Search);
                    await hub.LoadSearchFilterValuesCommand.ExecuteAsync();
                    var view = new WorkHubView { DataContext = hub, Background = Brushes.White };
                    window = new Window { Content = view, Width = 1000, Height = 820, Title = "Task · search filters verification" };
                    window.Show(); window.Activate(); Pump();
                    var expander = Find<Expander>(view, "SearchFiltersExpander"); expander.IsExpanded = true; Pump();
                    var project = Find<ComboBox>(view, "SearchProjectFilter");
                    Assert.Equal("Проект для поиска", new ComboBoxAutomationPeer(project).GetName());
                    Assert.True(project.IsEnabled); project.SelectedIndex = 0; Pump(); Assert.Equal(SearchProjects.Id, hub.SearchProject?.Id);
                    var from = Find<DatePicker>(view, "SearchFromFilter"); var to = Find<DatePicker>(view, "SearchToFilter");
                    from.SelectedDate = new DateTime(2026, 10, 17); to.SelectedDate = from.SelectedDate; Pump();
                    Assert.Equal(from.SelectedDate, hub.SearchFromDate); Assert.Equal(to.SelectedDate, hub.SearchToDate);
                    var lifecycle = Find<ComboBox>(view, "SearchLifecycleFilter");
                    lifecycle.SelectedIndex = 2; Pump();
                    Assert.Equal(Task.Desktop.Work.DesktopSearchLifecycle.Completed, Assert.Single(hub.SearchFilters.Lifecycle));
                    Assert.Equal("Состояние поиска", new ComboBoxAutomationPeer(lifecycle).GetName());
                    hub.SearchQuery = "alpha";
                    to.SelectedDate = from.SelectedDate!.Value.AddDays(-1); Pump();
                    Assert.False(Find<Button>(view, "GlobalSearchButton").IsEnabled);
                    to.SelectedDate = from.SelectedDate; Pump();
                    Assert.True(Find<Button>(view, "GlobalSearchButton").IsEnabled);
                    hub.SearchQuery = "";
                    var dateEditor = Descendants<System.Windows.Controls.Primitives.DatePickerTextBox>(from).Single();
                    Assert.True(dateEditor.Focus()); Assert.True(dateEditor.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next))); Pump();
                    Assert.NotNull(Keyboard.FocusedElement); // Native WPF traversal exits the date editor.
                    var reset = Find<Button>(view, "ResetSearchFilters");
                    Assert.True(reset.IsTabStop); Assert.True(reset.Focusable); Assert.Equal("Сбросить фильтры", new ButtonAutomationPeer(reset).GetName());
                    var files = Find<CheckBox>(view, "SearchFilesFilter"); Assert.True(files.IsThreeState); files.IsChecked = true; Pump(); Assert.True(hub.SearchHasFiles);
                    Save(view, "search-filters-ready.png");
                    reset.Command.Execute(reset.CommandParameter); Pump(); Assert.Null(hub.SearchProject); Assert.Null(hub.SearchFromDate); Assert.Null(hub.SearchHasFiles); Assert.Empty(hub.SearchFilters.Lifecycle);
                    hub.UpdateCapabilities(["Search.Use"]); Pump(); Assert.False(project.IsEnabled); Assert.Empty(project.Items);
                    Assert.False(Find<ComboBox>(view, "SearchContactFilter").IsEnabled);
                    window.Width = 680; Pump(); Save(view, "search-filters-narrow-forbidden.png");
                    var bounds = reset.TransformToAncestor(view).TransformBounds(new Rect(reset.RenderSize)); Assert.True(bounds.Right <= view.ActualWidth + 1);
                    using var personal = new WorkHubViewModel(new WorkHubViewModelTests.FakeClient(), ["Search.Use"], personal: true);
                    var panel = Descendants<SearchFiltersView>(view).Single(); panel.DataContext = personal; Pump(); Assert.Equal(Visibility.Collapsed, panel.Visibility);
                    done.SetResult();
                }
                catch (Exception error) { done.SetException(error); }
                finally { window?.Close(); app.Shutdown(); }
            });
            app.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject => Descendants<T>(root).Single(control => AutomationProperties.GetAutomationId(control) == id);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index); if (child is T typed) yield return typed;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }
    private static void Save(FrameworkElement view, string name)
    {
        var directory = Environment.GetEnvironmentVariable("TASK_SEARCH_FILTER_EVIDENCE"); if (directory is null) return;
        Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(Path.Combine(directory, name)); encoder.Save(file);
    }
}
