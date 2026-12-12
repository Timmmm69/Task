using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.Controls;

public interface IQuickDeleteFeedback
{
    event Action<string, Func<AsyncTask>>? Deleted;
}

/// <summary>Window-scoped notices. Every confirmed deletion owns its own restore action and deadline.</summary>
public static class QuickDeleteNotice
{
    public static readonly DependencyProperty ObserveProperty = DependencyProperty.RegisterAttached(
        "Observe", typeof(bool), typeof(QuickDeleteNotice), new PropertyMetadata(false, ObserveChanged));
    public static bool GetObserve(DependencyObject target) => (bool)target.GetValue(ObserveProperty);
    public static void SetObserve(DependencyObject target, bool value) => target.SetValue(ObserveProperty, value);

    private static void ObserveChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not FrameworkElement element || !(bool)e.NewValue) return;
        IQuickDeleteFeedback? current = null;
        void ShowHere(string message, Func<AsyncTask> undo) => Show(element, message, undo);
        void Bind(IQuickDeleteFeedback? source)
        {
            if (current != null) current.Deleted -= ShowHere;
            current = source;
            if (current != null) current.Deleted += ShowHere;
        }
        element.Loaded += (_, _) => Bind(element.DataContext as IQuickDeleteFeedback);
        element.Unloaded += (_, _) => Bind(null);
        element.DataContextChanged += (_, args) => { if (element.IsLoaded) Bind(args.NewValue as IQuickDeleteFeedback); };
    }
    internal static readonly TimeSpan UndoPeriod = TimeSpan.FromSeconds(8);
    private static readonly DependencyProperty HostProperty = DependencyProperty.RegisterAttached(
        "Host", typeof(ScrollViewer), typeof(QuickDeleteNotice));

    public static void Show(FrameworkElement owner, string message, Func<AsyncTask> undo)
    {
        var window = owner as Window ?? Window.GetWindow(owner);
        if (window?.Content is not Grid root) return;
        var host = (ScrollViewer?)root.GetValue(HostProperty);
        if (host is null)
        {
            host = new ScrollViewer
            {
                Content = new StackPanel(),
                MaxHeight = 180,
                MaxWidth = 500,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(12, 0, 12, 24),
                Focusable = false
            };
            Grid.SetColumnSpan(host, Math.Max(1, root.ColumnDefinitions.Count));
            Grid.SetRowSpan(host, Math.Max(1, root.RowDefinitions.Count));
            Panel.SetZIndex(host, int.MaxValue);
            root.SetValue(HostProperty, host);
            root.Children.Add(host);
        }
        var stack = (StackPanel)host.Content;
        var subject = QuickDeleteButton.CurrentSubject;
        var label = new TextBlock { Text = message, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        if (!string.IsNullOrWhiteSpace(subject))
        {
            label.ToolTip = subject;
            label.Text = $"{message} · {subject}";
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.TextWrapping = TextWrapping.NoWrap;
        }
        label.SetResourceReference(TextBlock.ForegroundProperty, "Task.Brush.Text.Primary");
        var button = new Button { Content = "Отменить", Margin = new Thickness(10, 0, 0, 0), MinHeight = 32 };
        button.SetResourceReference(FrameworkElement.StyleProperty, "Task.Button.Secondary");
        AutomationProperties.SetName(button, label.Text + ". Отменить");
        var contents = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        contents.Children.Add(button);
        contents.Children.Add(label);
        var notice = new Border
        {
            Padding = new Thickness(12, 4, 4, 4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 2, 0, 2),
            Child = contents
        };
        notice.SetResourceReference(Border.BackgroundProperty, "Task.Brush.Surface.Base");
        notice.SetResourceReference(Border.BorderBrushProperty, "Task.Brush.Border.Default");
        AutomationProperties.SetLiveSetting(label, AutomationLiveSetting.Polite);
        stack.Children.Add(notice);
        UiMotion.Enter(notice, 160, y: 6);
        host.ScrollToBottom();
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(label)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = UndoPeriod };
        bool restoring = false;
        bool removed = false;
        void Remove()
        {
            if (removed) return;
            removed = true;
            timer.Stop();
            window.Closed -= WindowClosed;
            stack.Children.Remove(notice);
            if (stack.Children.Count == 0)
            {
                root.Children.Remove(host);
                root.ClearValue(HostProperty);
            }
        }
        void WindowClosed(object? sender, EventArgs args) => Remove();
        window.Closed += WindowClosed;
        timer.Tick += (_, _) => Remove();
        button.Click += async (_, _) =>
        {
            if (restoring) return;
            if (clock.Elapsed >= UndoPeriod) { Remove(); return; }
            restoring = true;
            timer.Stop();
            button.IsEnabled = false;
            try { await undo(); Remove(); }
            catch (Exception)
            {
                label.Text = "Не удалось отменить удаление. Проверьте подключение и обновите список.";
                button.Visibility = Visibility.Collapsed;
                if (window.IsLoaded) { timer.Interval = UndoPeriod; timer.Start(); }
            }
        };
        timer.Start();
    }
}
