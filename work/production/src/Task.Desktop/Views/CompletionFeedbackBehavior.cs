using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Task.Desktop.Controls;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Views;

/// <summary>Emphasize only the acknowledged status change, without affecting layout or focus.</summary>
public static class CompletionFeedbackBehavior
{
    public static readonly DependencyProperty FeedbackProperty = DependencyProperty.RegisterAttached(
        "Feedback", typeof(TaskCompletionFeedback), typeof(CompletionFeedbackBehavior),
        new PropertyMetadata(null, OnFeedbackChanged));
    public static TaskCompletionFeedback? GetFeedback(DependencyObject element) =>
        (TaskCompletionFeedback?)element.GetValue(FeedbackProperty);
    public static void SetFeedback(DependencyObject element, TaskCompletionFeedback? value) => element.SetValue(FeedbackProperty, value);

    private static void OnFeedbackChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not FrameworkElement element) return;
        Reset(element);
        element.Loaded -= OnLoaded;
        element.Unloaded -= OnUnloaded;
        element.DataContextChanged -= OnDataContextChanged;
        if (args.NewValue is null) return;
        element.Loaded += OnLoaded;
        element.Unloaded += OnUnloaded;
        element.DataContextChanged += OnDataContextChanged;
        if (element.IsLoaded) Play(element);
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => Play((FrameworkElement)sender);
    private static void OnUnloaded(object sender, RoutedEventArgs args) => Reset((FrameworkElement)sender);
    private static void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs args) => Reset((FrameworkElement)sender);

    private static void Play(FrameworkElement element)
    {
        // Recheck the Windows setting at presentation time, including changes during a request.
        if (!UiMotion.Enabled || element.DataContext is not TaskItemViewModel row
            || GetFeedback(element)?.TryPlay(row.Id, row.Source.Version) != true) return;
        var milliseconds = (int)TaskCompletionFeedback.Duration.TotalMilliseconds;
        var animation = UiMotion.From(0.55, milliseconds);
        if (element.RenderTransform == Transform.Identity)
            element.SetCurrentValue(UIElement.RenderTransformProperty, new ScaleTransform());
        if (element.RenderTransform is ScaleTransform { IsFrozen: false } scale)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, UiMotion.From(0.62, milliseconds));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, UiMotion.From(0.62, milliseconds));
        }
        animation.Completed += (_, _) => Reset(element);
        element.BeginAnimation(UIElement.OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private static void Reset(FrameworkElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (element.RenderTransform is not ScaleTransform { IsFrozen: false } scale) return;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }
}
