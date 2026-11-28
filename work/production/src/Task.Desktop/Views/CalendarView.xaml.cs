using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Task.Desktop.Calendar;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Views;

public partial class CalendarView : UserControl
{
    public static readonly RoutedEvent OpenRemindersRequestedEvent = EventManager.RegisterRoutedEvent(
        "OpenRemindersRequested", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(CalendarView));

    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly DispatcherTimer _slotTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private CalendarViewModel? _subscribed;
    private DateOnly? _revealedMonthDate;
    private bool _openingDatePicker;

    public CalendarView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Subscribe(DataContext as CalendarViewModel);
            _subscribed?.RefreshCurrentTime();
            _clockTimer.Start();
        };
        Unloaded += (_, _) =>
        {
            _clockTimer.Stop();
            _slotTimer.Stop();
            Subscribe(null);
        };
        DataContextChanged += (_, e) =>
        {
            if (IsLoaded) Subscribe(e.NewValue as CalendarViewModel);
        };
        _clockTimer.Tick += (_, _) => _subscribed?.RefreshCurrentTime();
        _slotTimer.Tick += (_, _) =>
        {
            _slotTimer.Stop();
            if (_subscribed is { } calendar) calendar.ShowFreeTimeHighlight = false;
        };
    }

    private void Subscribe(CalendarViewModel? calendar)
    {
        if (_subscribed is { } previous)
        {
            previous.FreeTimeChosen -= OnFreeTimeChosen;
            previous.PropertyChanged -= OnCalendarChanged;
            previous.ShowFreeTimeHighlight = false;
        }
        _revealedMonthDate = null;
        _subscribed = calendar;
        if (calendar is not null)
        {
            calendar.FreeTimeChosen += OnFreeTimeChosen;
            calendar.PropertyChanged += OnCalendarChanged;
        }
    }

    private void OnCalendarChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CalendarViewModel.Days))
        {
            _revealedMonthDate = null;
            CalendarTimelineScroll.ScrollToTop();
        }
    }

    private void OnFreeTimeChosen(FreeTimeSlot slot)
    {
        if (_subscribed is not { } calendar) return;
        calendar.RevealAgendaSlot();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            CalendarTimelineScroll.Focus();
            _slotTimer.Stop();
            _slotTimer.Start();
        });
    }

    private void OnHourLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed?.ChosenFreeTime is not { } slot || sender is not FrameworkElement row
            || row.DataContext is not CalendarAgendaHour { Position.Time: { } time }
            || time.Hour != TimeZoneInfo.ConvertTime(slot.StartUtc, slot.Zone).Hour) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (row.IsVisible && _subscribed?.ChosenFreeTime == slot)
                row.BringIntoView();
        });
    }

    private void OnMonthDateLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CalendarAgendaDay { Day.IsSelectedDate: true } day } button
            || _revealedMonthDate == day.Day.Date) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!button.IsVisible || !day.Day.IsSelectedDate || _revealedMonthDate == day.Day.Date) return;
            _revealedMonthDate = day.Day.Date;
            if (CalendarTimelineScroll.Content is not UIElement content) return;
            var rowTop = Math.Max(0, button.TranslatePoint(new Point(), content).Y - 4);
            var viewportTop = CalendarTimelineScroll.VerticalOffset;
            const double dateAndEntriesHeight = 95;
            if (rowTop < viewportTop || rowTop + dateAndEntriesHeight > viewportTop + CalendarTimelineScroll.ViewportHeight)
                CalendarTimelineScroll.ScrollToVerticalOffset(rowTop);
        });
    }

    private void OnWeekSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not ItemsControl items) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var panel = FindWeekGrid(items);
            if (panel is not null)
                panel.Columns = items.ActualWidth >= 880 ? 4 : items.ActualWidth >= 620 ? 3 : 2;
        });
    }

    private static UniformGrid? FindWeekGrid(DependencyObject element)
    {
        if (element is UniformGrid grid) return grid;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            if (FindWeekGrid(VisualTreeHelper.GetChild(element, index)) is { } found) return found;
        return null;
    }

    private async void OnOpenDay(object sender, RoutedEventArgs e)
    {
        if (DataContext is CalendarViewModel calendar && sender is FrameworkElement { DataContext: CalendarAgendaDay day })
            await calendar.OpenAgendaDayAsync(day);
    }

    private void OnOpenDayList(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CalendarViewModel calendar || sender is not FrameworkElement { DataContext: CalendarAgendaDay day }) return;
        calendar.SelectedItem = null;
        calendar.AgendaDayList = day;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => DayListPanel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
    }

    private void OnCloseDayList(object sender, RoutedEventArgs e)
    {
        if (DataContext is CalendarViewModel calendar) calendar.AgendaDayList = null;
        CalendarTimelineScroll.Focus();
    }

    private void OnChooseDate(object sender, RoutedEventArgs e)
    {
        _openingDatePicker = true;
        CalendarPicker.DisplayDate = (DataContext as CalendarViewModel)?.SelectedDate ?? DateTime.Today;
        CalendarDatePopup.IsOpen = true;
        _openingDatePicker = false;
        CalendarPicker.Focus();
    }

    private void OnCalendarDateSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_openingDatePicker || !CalendarDatePopup.IsOpen || CalendarPicker.SelectedDate is not { } date
            || DataContext is not CalendarViewModel calendar) return;
        CalendarDatePopup.IsOpen = false;
        calendar.SelectedDate = date;
    }

    private void OnDatePopupClosed(object? sender, EventArgs e) => CalendarDateButton.Focus();

    private void OnDatePopupKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        CalendarDatePopup.IsOpen = false;
        e.Handled = true;
    }

    private void OnClearSearch(object sender, RoutedEventArgs e)
    {
        if (DataContext is CalendarViewModel calendar) calendar.AgendaQuery = "";
    }

    private void OnMoreActions(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CalendarViewModel calendar || sender is not Button { Tag: CalendarDraftPosition position } button) return;
        if (position.MonthOnly)
        {
            if (calendar.CanCreateAgendaTask && calendar.CreateTaskDraft is { } create)
                await create(position, CancellationToken.None);
            return;
        }
        if (!calendar.CanCreateAgendaTask && !calendar.NewEventCommand.CanExecute(position)) return;
        var createMenu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        if (calendar.CanCreateAgendaTask && calendar.CreateTaskDraft is { } createTask)
        {
            var task = new MenuItem { Header = "Новая задача" };
            task.Click += async (_, _) =>
            {
                if (calendar.CanCreateAgendaTask) await createTask(position, CancellationToken.None);
            };
            createMenu.Items.Add(task);
        }
        if (calendar.NewEventCommand.CanExecute(position))
        {
            createMenu.Items.Add(new MenuItem { Header = "Новое событие", Command = calendar.NewEventCommand, CommandParameter = position });
        }
        createMenu.IsOpen = true;
    }

    private void OnEntryContextOpening(object sender, ContextMenuEventArgs e)
    {
        if (DataContext is not CalendarViewModel calendar || sender is not Button { DataContext: CalendarItemViewModel item, ContextMenu: { } menu }) return;
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = "Открыть детали", Command = calendar.SelectItemCommand, CommandParameter = item });
        if (calendar.CompleteAgendaTaskCommand.CanExecute(item))
            menu.Items.Add(new MenuItem { Header = "Отметить выполненной", Command = calendar.CompleteAgendaTaskCommand, CommandParameter = item });
    }

    private async void OnOpenTask(object sender, RoutedEventArgs e)
    {
        if (DataContext is CalendarViewModel { SelectedItem: { IsCalendarEvent: false } item, OpenAgendaTask: { } open })
            await open(item.Id, CancellationToken.None);
    }

    private void OnOpenReminders(object sender, RoutedEventArgs e) => RaiseEvent(new RoutedEventArgs(OpenRemindersRequestedEvent));

    private void OnClearSelection(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CalendarViewModel calendar) return;
        calendar.SelectedItem = null;
        if (calendar.AgendaDayList is not null)
            DayListPanel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        else CalendarTimelineScroll.Focus();
    }

    private void OnEditorTitleIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox title)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, title.Focus);
    }

    private void OnEditorPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not CalendarViewModel calendar
            || !calendar.CancelEditorCommand.CanExecute(null)) return;
        _ = calendar.CancelEditorCommand.ExecuteAsync();
        CalendarTimelineScroll.Focus();
        e.Handled = true;
    }

    public void CyclePersonalFocus()
    {
        if (CalendarTimelineScroll.IsKeyboardFocusWithin)
        {
            if (CalendarInspector.IsVisible)
                CalendarInspector.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            else if (DayListPanel.IsVisible)
                DayListPanel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            else CalendarDateButton.Focus();
        }
        else CalendarTimelineScroll.Focus();
    }

    private void OnCalendarPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (DataContext is not CalendarViewModel calendar || calendar.Editor is not null || calendar.Recurrence?.IsOpen == true) return;
        if (e.Key == Key.Escape && calendar.ShowFreeTime)
        {
            _ = calendar.CloseFreeTimeCommand.ExecuteAsync();
            CalendarTimelineScroll.Focus();
        }
        else if (e.Key == Key.Escape && calendar.SelectedItem is not null) OnClearSelection(sender, e);
        else if (e.Key == Key.Escape && calendar.AgendaDayList is not null) OnCloseDayList(sender, e);
        else if (e.Key == Key.F6) CyclePersonalFocus();
        else return;
        e.Handled = true;
    }
}

public sealed class CalendarNullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
