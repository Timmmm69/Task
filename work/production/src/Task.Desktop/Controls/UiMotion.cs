using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Task.Desktop.Controls;

/// <summary>Short, interruptible presentation effects. The bound state is always the final frame.</summary>
internal static class UiMotion
{
    internal static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    internal static DoubleAnimation From(double value, int milliseconds) => new()
    {
        From = value,
        Duration = TimeSpan.FromMilliseconds(milliseconds),
        FillBehavior = FillBehavior.Stop,
        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
    };

    internal static void Fade(UIElement element, int milliseconds, double fromOpacity = 0.65)
    {
        if (Enabled) element.BeginAnimation(UIElement.OpacityProperty, From(fromOpacity, milliseconds));
    }

    internal static void Enter(FrameworkElement element, int milliseconds, double x = 0, double y = 0,
        double fromOpacity = 0.65)
    {
        if (!Enabled) return;
        Fade(element, milliseconds, fromOpacity);
        if (x == 0 && y == 0) return;
        if (element.RenderTransform == Transform.Identity)
            element.SetCurrentValue(UIElement.RenderTransformProperty, new TranslateTransform());
        if (element.RenderTransform is not TranslateTransform { IsFrozen: false } offset ||
            (double)offset.GetAnimationBaseValue(TranslateTransform.XProperty) != 0 ||
            (double)offset.GetAnimationBaseValue(TranslateTransform.YProperty) != 0)
            return;
        offset.BeginAnimation(TranslateTransform.XProperty, x == 0 ? null : From(x, milliseconds));
        offset.BeginAnimation(TranslateTransform.YProperty, y == 0 ? null : From(y, milliseconds));
    }

    // Only move the selection background. Labels, hit targets and keyboard focus stay in place.
    internal static void Selection(ListBox list, SelectionChangedEventArgs change, string part, int milliseconds)
    {
        if (!Enabled || !list.IsVisible || !ReferenceEquals(change.OriginalSource, list)
            || change.AddedItems.Count != 1 || change.RemovedItems.Count != 1
            || list.ItemContainerGenerator.ContainerFromItem(change.AddedItems[0]) is not ListBoxItem current
            || list.ItemContainerGenerator.ContainerFromItem(change.RemovedItems[0]) is not ListBoxItem previous
            || !previous.IsVisible || !current.IsVisible || current.Template?.FindName(part, current) is not Border marker)
            return;

        var delta = previous.TranslatePoint(new Point(), current).Y;
        // Avoid sweeping across unrelated items during a long jump.
        var limit = Math.Min(40, current.ActualHeight);
        Enter(marker, milliseconds, y: Math.Clamp(delta, -limit, limit), fromOpacity: 0.3);
    }

    internal static void Restored(ListBox list, object? item)
    {
        if (item is null || !Enabled || !list.IsVisible) return;
        // Wait for the refreshed list to generate its visible rows. Never scroll on behalf of Undo.
        list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!list.IsVisible || list.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem row
                || !row.IsVisible || !ReferenceEquals(row.DataContext, item)
                || row.Template?.FindName("Row", row) is not Border surface) return;
            EnterRow(surface, 240);
        });
    }

    internal static void EnterRow(FrameworkElement row, int milliseconds)
    {
        if (!Enabled) return;
        Enter(row, milliseconds, y: -5, fromOpacity: 0.25);
        row.DataContextChanged += OnRecycled;
        row.Unloaded += OnRowUnloaded;
    }

    private static void OnRowUnloaded(object sender, RoutedEventArgs e) => ResetRow((FrameworkElement)sender);
    private static void OnRecycled(object sender, DependencyPropertyChangedEventArgs e) => ResetRow((FrameworkElement)sender);

    private static void ResetRow(FrameworkElement surface)
    {
        surface.DataContextChanged -= OnRecycled;
        surface.Unloaded -= OnRowUnloaded;
        surface.BeginAnimation(UIElement.OpacityProperty, null);
        if (surface.RenderTransform is TranslateTransform { IsFrozen: false } offset)
            offset.BeginAnimation(TranslateTransform.YProperty, null);
    }
}
