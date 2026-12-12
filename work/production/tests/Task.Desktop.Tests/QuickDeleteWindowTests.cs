using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Task.Desktop.Controls;
using Task.Desktop.Modes;
using Task.Desktop.Personal;
using Task.Desktop.TaskApi;
using Task.Desktop.Views;
using Task.Domain;
using Task.Desktop.ViewModels;
using Task.Desktop.Work;
using Task.Desktop.Tests.Work;

namespace Task.Desktop.Tests;

public sealed class QuickDeleteWindowTests
{
    [Fact]
    public async System.Threading.Tasks.Task ServerFailure_LeavesConfirmedInteractionVisibleAndProducesNoUndoReceipt()
    {
        var api = new InteractionsViewModelTests.Client();
        var record = api.Record(); api.Values = [record];
        api.Trash = (_, _, _) => new DesktopWorkResult<bool>.ServerUnavailable();
        using var viewModel = api.Model(); await viewModel.RefreshCommand.ExecuteAsync();
        await viewModel.OpenAsync(record.Id);
        Assert.Equal(record.Id, Assert.Single(viewModel.Items).Id);
        Assert.Equal(record.Id, viewModel.Details?.Id);

        var receipt = await viewModel.TrashDetailsAsync();

        Assert.Null(receipt);
        Assert.Equal(record.Id, Assert.Single(viewModel.Items).Id);
        Assert.Equal(record.Id, viewModel.Details?.Id);
    }

    [Fact]
    public async System.Threading.Tasks.Task PersonalTaskBrowser_RowDeleteUndoUsesTheClickedTask()
    {
        var root = Path.Combine(Path.GetTempPath(), "Task-quick-delete-window", Guid.NewGuid().ToString("N"));
        try
        {
            await QuickDeleteTestWindow.RunAsync(async () =>
            {
                using var store = new PersonalTaskStore(new(root));
                var first = store.Create(new DesktopCreateTaskCommand("Первая реальная задача", DesktopTaskPriority.Normal));
                var second = store.Create(new DesktopCreateTaskCommand("Вторая реальная задача", DesktopTaskPriority.Normal));
                var third = store.Create(new DesktopCreateTaskCommand("Третья реальная задача", DesktopTaskPriority.Normal));
                using var model = new PersonalTasksViewModel(new PersonalTasksClient(store), [new PersonalSection("Задачи", "")]);
                await model.RefreshAsync();
                var initialOrder = model.Items.Select(item => item.Source.Id).ToArray();
                model.Selected = model.Items.Single(item => item.Source.Id == first.Id);

                var view = new PersonalTaskBrowserView { DataContext = model };
                var shell = new Grid(); shell.Children.Add(view);
                var window = new Window { Content = shell, Width = 620, Height = 480, ShowInTaskbar = false };
                window.Show();
                await DrainAsync(); window.UpdateLayout();
                await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);

                var delete = FindDescendants<QuickDeleteButton>(window)
                    .Single(button => button.DataContext is PersonalTaskItem item && item.Source.Id == second.Id);
                delete.Focus(); await System.Threading.Tasks.Task.Delay(160); await DrainAsync();
                Assert.True(delete.IsHitTestVisible);
                Capture(window, "personal-row-before.png");
                ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(delete).GetPattern(PatternInterface.Invoke)!).Invoke();
                await WaitUntilAsync(() => model.Items.Count == 2);
                window.UpdateLayout();
                await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                Assert.NotNull(store.Get(first.Id));
                Assert.Null(store.Get(second.Id));
                var secondDelete = FindDescendants<QuickDeleteButton>(window)
                    .Single(button => button.DataContext is PersonalTaskItem item && item.Source.Id == first.Id);
                ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(secondDelete).GetPattern(PatternInterface.Invoke)!).Invoke();
                await WaitUntilAsync(() => model.Items.Count == 1);
                Assert.Null(store.Get(first.Id));
                Assert.Equal(third.Id, Assert.Single(model.Items).Source.Id);
                var undoButtons = FindDescendants<Button>(window).Where(button => Equals(button.Content, "Отменить")).ToArray();
                Assert.Equal(2, undoButtons.Length);
                window.UpdateLayout();
                await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                Capture(window, "personal-row-two-undo-notices.png");
                ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(undoButtons[^1]).GetPattern(PatternInterface.Invoke)!).Invoke();
                await WaitUntilAsync(() => model.Items.Count == 2);
                var remainingUndo = FindDescendants<Button>(window).Single(button => Equals(button.Content, "Отменить"));
                ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(remainingUndo).GetPattern(PatternInterface.Invoke)!).Invoke();
                await WaitUntilAsync(() => model.Items.Count == 3);
                Assert.NotNull(store.Get(second.Id));
                Assert.Equal(initialOrder, model.Items.Select(item => item.Source.Id));
                window.UpdateLayout(); await System.Threading.Tasks.Task.Delay(160); await DrainAsync();
                var restored = FindDescendants<ListBoxItem>(window).Single(row => row.DataContext is PersonalTaskItem task && task.Source.Id == second.Id);
                var surface = (Border)restored.Template.FindName("Row", restored);
                Assert.Equal(UiMotion.Enabled, surface.RenderTransform is TranslateTransform);
                Capture(window, "personal-row-after.png");
                Capture(window, "personal-row-scale-150.png", 144);
                window.Width = 390; window.Height = 720; window.UpdateLayout();
                Assert.True(view.ActualWidth <= 390);
                var narrowScroll = FindDescendants<ScrollViewer>(window)
                    .OrderByDescending(scrollViewer => scrollViewer.ExtentHeight - scrollViewer.ViewportHeight)
                    .FirstOrDefault();
                narrowScroll?.ScrollToVerticalOffset(Math.Max(0, narrowScroll.ExtentHeight - narrowScroll.ViewportHeight));
                await DrainAsync();
                Capture(window, "personal-row-narrow.png");
                window.Close();
            });
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async System.Threading.Tasks.Task IsolatedWindow_DeleteUndoAndKeyboardKeepTheCorrectRows()
    {
        await QuickDeleteTestWindow.RunAsync(async () =>
        {
            var records = new ObservableCollection<string>(["Первая задача", "Вторая задача"]);
            var host = CreateHost(records);
            host.Show();
            await DrainAsync();

            var delete = FindDescendants<QuickDeleteButton>(host).Single(button => Equals(button.DataContext, "Вторая задача"));
            Assert.Equal("Удалить задачу", delete.ToolTip);
            Assert.Equal(32, delete.Width);
            Assert.False(delete.IsHitTestVisible);
            var secondRow = FindDescendants<Grid>(host).Single(row => Equals(row.DataContext, "Вторая задача"));
            secondRow.Focus();
            await DrainAsync();
            Assert.True(delete.IsHitTestVisible);
            await System.Threading.Tasks.Task.Delay(160);
            await DrainAsync();
            Assert.NotNull(delete.Template);
            Assert.InRange(delete.Opacity, 0.99, 1.0);
            Capture(host, "quick-delete-before.png");

            ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(delete).GetPattern(PatternInterface.Invoke)!).Invoke();
            await DrainAsync();
            host.UpdateLayout();
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            await System.Threading.Tasks.Task.Delay(160);
            await DrainAsync();
            Assert.Equal(["Первая задача"], records);
            Assert.NotNull(FindDescendants<Button>(host).SingleOrDefault(b => Equals(b.Content, "Отменить")));
            Capture(host, "quick-delete-after.png");

            var undo = FindDescendants<Button>(host).Single(b => Equals(b.Content, "Отменить"));
            ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(undo).GetPattern(PatternInterface.Invoke)!).Invoke();
            await DrainAsync();
            Assert.Equal(["Первая задача", "Вторая задача"], records);

            var firstRow = FindDescendants<Grid>(host).Single(row => Equals(row.DataContext, "Первая задача"));
            firstRow.Focus();
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(firstRow), 0, Key.Delete)
            { RoutedEvent = Keyboard.KeyDownEvent };
            firstRow.RaiseEvent(key);
            await DrainAsync();
            Assert.True(key.Handled);
            Assert.Equal(["Вторая задача"], records);
            host.Close();
        });
    }

    [Fact]
    public async System.Threading.Tasks.Task IsolatedWindow_NoticeExpiresAfterEightSeconds()
    {
        await QuickDeleteTestWindow.RunAsync(async () =>
        {
            var records = new ObservableCollection<string>(["Задача"]);
            var host = CreateHost(records);
            host.Show();
            await DrainAsync();
            host.UpdateLayout();
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            QuickDeleteNotice.Show(host, "Задача удалена", () => System.Threading.Tasks.Task.CompletedTask);
            host.UpdateLayout();
            Assert.NotNull(FindDescendants<Button>(host).SingleOrDefault(b => Equals(b.Content, "Отменить")));
            await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(8.3));
            await DrainAsync();
            Assert.Null(FindDescendants<Button>(host).SingleOrDefault(b => Equals(b.Content, "Отменить")));
            host.Close();
        }, TimeSpan.FromSeconds(15));
    }

    private static Window CreateHost(ObservableCollection<string> records)
    {
        var rows = new StackPanel { Margin = new Thickness(24) };
        var host = new Window { Width = 680, Height = 360, ShowInTaskbar = false };
        void Add(string value)
        {
            var row = new Grid { DataContext = value, Focusable = true, Margin = new Thickness(0, 4, 0, 4) };
            QuickDeleteButton.SetIsRow(row, true);
            row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = value, VerticalAlignment = VerticalAlignment.Center });
            var trash = new QuickDeleteButton { ToolTip = "Удалить задачу", DataContext = value };
            Grid.SetColumn(trash, 1);
            trash.Click += (_, _) =>
            {
                var index = records.IndexOf(value);
                records.Remove(value);
                rows.Children.Remove(row);
                QuickDeleteNotice.Show(host, "Задача удалена", () =>
                {
                    records.Insert(index, value);
                    rows.Children.Insert(index, row);
                    return System.Threading.Tasks.Task.CompletedTask;
                });
            };
            row.Children.Add(trash); rows.Children.Add(row);
        }
        foreach (var value in records) Add(value);
        host.Content = new Grid { Children = { rows } };
        return host;
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T found) yield return found;
            foreach (var nested in FindDescendants<T>(child)) yield return nested;
        }
    }

    private static async System.Threading.Tasks.Task DrainAsync() =>
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);

    private static async System.Threading.Tasks.Task WaitUntilAsync(Func<bool> predicate)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (predicate()) return;
            await System.Threading.Tasks.Task.Delay(100); await DrainAsync();
        }
        Assert.True(predicate(), "The isolated UI did not reach the expected state.");
    }

    private static void Capture(Window window, string name, double dpi = 96)
    {
        var folder = Environment.GetEnvironmentVariable("TASK_QUICK_DELETE_EVIDENCE");
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        var scale = dpi / 96;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * scale), (int)Math.Ceiling(window.ActualHeight * scale), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(folder, name)); encoder.Save(stream);
    }

}

internal static class QuickDeleteTestWindow
{
    private static readonly Lazy<Dispatcher> TestDispatcher = new(() =>
    {
        // The process-level Application may be initialized by another Windows test. Its dispatcher owns deferred WPF resources.
        if (System.Windows.Application.Current is { } existing) return existing.Dispatcher;
        var ready = new System.Threading.Tasks.TaskCompletionSource<Dispatcher>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });

    internal static System.Threading.Tasks.Task RunAsync(Func<System.Threading.Tasks.Task> action, TimeSpan? timeout = null) =>
        TestDispatcher.Value.InvokeAsync(async () =>
        {
            var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            // Only add and remove our own resources. Other Windows tests can own styles on another dispatcher.
            var resources = new ResourceDictionary();
            resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/Task.Desktop;component/Resources/Theme.xaml", UriKind.Relative)));
            resources["Task.BooleanToVisibilityConverter"] = new BooleanToVisibilityConverter();
            app.Resources.MergedDictionaries.Add(resources);
            try { await action(); }
            finally { app.Resources.MergedDictionaries.Remove(resources); }
        }).Task.Unwrap().WaitAsync(timeout ?? TimeSpan.FromSeconds(15));
}
