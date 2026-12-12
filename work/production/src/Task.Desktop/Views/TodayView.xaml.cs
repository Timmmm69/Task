using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Task.Desktop.Controls;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Views;

public partial class TodayView : UserControl
{
    private TodayViewModel? _observedViewModel;
    private UIElement? _actionFocus;

    public TodayView()
    {
        InitializeComponent();
        TodayInspectorRegionExpansion.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(AnimateInspector));
        DataContextChanged += (_, _) => ObserveViewModel();
        Unloaded += (_, _) => ObserveViewModel(detach: true);
        Loaded += (_, _) => ObserveViewModel();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _observedViewModel?.CancelTransitionCommand.CanExecute(null) == true)
            {
                _observedViewModel.CancelTransitionCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && TodayPlanningPanel.IsKeyboardFocusWithin
                && _observedViewModel?.CancelPlanningCommand.CanExecute(null) == true)
            {
                _observedViewModel.CancelPlanningCommand.Execute(null);
                e.Handled = true;
            }
        };
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (DataContext is TodayViewModel viewModel)
                TimelineScrollViewer.ScrollToVerticalOffset(viewModel.InitialTimelineOffset);
        });
    }

    // Animate only header clicks (including Space), never expansion restored from ViewState.
    private void AnimateInspector(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not ToggleButton { Name: "HeaderToggle" } header || !IsVisible) return;
        var expanded = TodayInspectorRegionExpansion.IsExpanded;
        var start = TodayInspectorRow.ActualHeight;
        TodayInspectorRow.BeginAnimation(RowDefinition.MaxHeightProperty, null);
        TodayInspectorBody.BeginAnimation(VisibilityProperty, null);
        if (!UiMotion.Enabled) return;

        var duration = TimeSpan.FromMilliseconds(190);
        DoubleAnimation Change(double from, double to) => new(from, to, duration)
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

        // Measure the bound end state, then keep the content visible while the row closes.
        UpdateLayout();
        var end = TodayInspectorRow.ActualHeight;
        if (!expanded)
        {
            var hold = new ObjectAnimationUsingKeyFrames { Duration = duration, FillBehavior = FillBehavior.Stop };
            hold.KeyFrames.Add(new DiscreteObjectKeyFrame(Visibility.Visible, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            TodayInspectorBody.BeginAnimation(VisibilityProperty, hold);
        }
        TodayInspectorRow.BeginAnimation(RowDefinition.MaxHeightProperty, Change(start, end));

        if (header.Template.FindName("Chevron", header) is not FrameworkElement chevron) return;
        var from = (chevron.ReadLocalValue(RenderTransformProperty) as RotateTransform)?.Angle ?? (expanded ? 0 : 180);
        var rotation = new RotateTransform(expanded ? 180 : 0);
        chevron.RenderTransform = rotation;
        var turn = Change(from, rotation.Angle);
        turn.Completed += (_, _) =>
        {
            if (chevron.RenderTransform == rotation) chevron.ClearValue(RenderTransformProperty);
        };
        rotation.BeginAnimation(RotateTransform.AngleProperty, turn);
    }

    private void PlanningErrorUpdated(object sender, DataTransferEventArgs e)
    {
        if (sender is TextBlock { IsVisible: true, Text.Length: > 0 } error)
            UiMotion.Enter(error, 160, y: 3);
    }

    private void PlanningDateValidationError(object? sender, DatePickerDateValidationErrorEventArgs e)
    {
        e.ThrowException = false;
        _observedViewModel?.Planning?.SetDateInputError("Укажите допустимую дату: ДД.ММ.ГГГГ.");
    }

    private void PlanningDateLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is DatePicker date)
            _observedViewModel?.Planning?.SetDateInputError(string.IsNullOrWhiteSpace(date.Text)
                || DateTime.TryParse(date.Text, System.Globalization.CultureInfo.GetCultureInfo("ru-RU"),
                    System.Globalization.DateTimeStyles.None, out _) ? null : "Укажите допустимую дату: ДД.ММ.ГГГГ.");
    }

    private void ObserveViewModel(bool detach = false)
    {
        if (_observedViewModel is not null) _observedViewModel.PropertyChanged -= OnQuickActionChanged;
        _observedViewModel = detach ? null : DataContext as TodayViewModel;
        if (_observedViewModel is not null) _observedViewModel.PropertyChanged += OnQuickActionChanged;
    }

    private void OnQuickActionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_observedViewModel is not { } vm) return;
        if (e.PropertyName == nameof(TodayViewModel.PlanningMessage) && vm.SavePlanningCommand.IsExecuting
            && vm.PlanningMessage is { Length: > 0 } && IsVisible)
        {
            // A confirmed save can scroll the inspector back to the top of the task.
            if (vm.Planning is { HasChanges: false } && vm.ActionMessage is { Length: > 0 })
                UiMotion.Enter(TodayActionFeedback, 180, y: -4, fromOpacity: 0.3);
            if (TodayPlanningFeedback.IsVisible) UiMotion.Enter(TodayPlanningFeedback, 180, y: 3);
        }
        if (e.PropertyName == nameof(TodayViewModel.IsActionBusy) && vm.IsActionBusy && IsKeyboardFocusWithin)
            _actionFocus ??= Keyboard.FocusedElement as UIElement;
        if (e.PropertyName == nameof(TodayViewModel.IsTransitionConfirmationVisible)
            && vm.IsTransitionConfirmationVisible && IsKeyboardFocusWithin)
        {
            _actionFocus ??= Keyboard.FocusedElement as UIElement;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (vm.IsTransitionConfirmationVisible && TodayConfirmTransitionButton.IsEnabled)
                { TodayConfirmTransitionButton.BringIntoView(); TodayConfirmTransitionButton.Focus(); }
            });
        }
        if (e.PropertyName is nameof(TodayViewModel.IsActionBusy) or nameof(TodayViewModel.IsTransitionConfirmationVisible)
            && !vm.IsActionBusy && !vm.IsTransitionConfirmationVisible && _actionFocus is { } previous)
        {
            _actionFocus = null;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (!IsVisible || (Keyboard.FocusedElement is UIElement focused && focused.IsVisible && focused.IsEnabled
                    && !IsKeyboardFocusWithin)) return;
                var target = previous.IsVisible && previous.IsEnabled ? previous
                    : TodayOpenSelectedButton.IsVisible && TodayOpenSelectedButton.IsEnabled ? TodayOpenSelectedButton
                    : (UIElement)TimelineScrollViewer;
                target.Focus();
            });
        }
    }
}
