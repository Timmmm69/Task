using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Views;

public partial class TaskDayPicker : UserControl
{
    private DateTime? _anchor;
    public TaskDayPicker()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => { _anchor = null; ShowDates(this, new()); };
        Picker.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space && Keyboard.FocusedElement is CalendarDayButton { DataContext: DateTime date })
            {
                Choose(date);
                e.Handled = true;
            }
        };
    }

    private void Pick(object sender, MouseButtonEventArgs e)
    {
        for (var node = e.OriginalSource as DependencyObject; node != null && node != Picker; node = VisualTreeHelper.GetParent(node))
            if (node is CalendarDayButton { DataContext: DateTime date })
            {
                Choose(date);
                e.Handled = true;
                break;
            }
    }

    private void Choose(DateTime date)
    {
        if (DataContext is not TaskCardEditor card) return;
        if (_anchor is { } first)
        {
            card.CalendarDate = date < first ? date : first;
            card.EndDate = date == first ? "" : (date > first ? date : first).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            _anchor = null;
        }
        else
        {
            _anchor = date;
            card.CalendarDate = date;
            card.EndDate = "";
        }
        Picker.DisplayDate = date;
        Highlight(card);
    }

    private void Shortcut(object sender, RoutedEventArgs e)
    {
        if (DataContext is not TaskCardEditor card) return;
        if (((Button)sender).Tag is not string tag) card.Date = card.EndDate = "";
        else if (tag is "0" or "1") card.SelectRelativeDay(tag == "0" ? 0 : 1);
        else card.SelectWeek(tag == "2" ? 0 : 1);
        ShowDates(sender, e);
    }

    private void ShowDates(object sender, RoutedEventArgs e)
    {
        if (DataContext is not TaskCardEditor card) return;
        _anchor = null;
        Picker.DisplayDate = card.CalendarDate ?? DateTime.Today;
        Highlight(card);
    }

    private void MonthChanged(object sender, CalendarDateChangedEventArgs e)
    {
        if (DataContext is TaskCardEditor card) Highlight(card);
    }

    private void Highlight(TaskCardEditor card)
    {
        Step.Text = _anchor.HasValue ? "Выберите конец или оставьте один день" : "Выберите начало";
        Picker.SelectedDates.Clear();
        if (card.CalendarDate is not { } start) return;
        var end = DateTime.TryParseExact(card.EndDate, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last) ? last : start;
        // Only select the visible six weeks, including adjacent-month cells.
        var month = DateOnly.FromDateTime(Picker.DisplayDate).DayNumber - Picker.DisplayDate.Day + 1;
        var low = Math.Max(month - 7, DateOnly.FromDateTime(start).DayNumber);
        var high = Math.Min(month + 41, DateOnly.FromDateTime(end).DayNumber);
        if (low <= high) Picker.SelectedDates.AddRange(DateOnly.FromDayNumber(low).ToDateTime(default), DateOnly.FromDayNumber(high).ToDateTime(default));
    }
}
