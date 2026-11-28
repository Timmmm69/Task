using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Task.Desktop.Personal;

namespace Task.Desktop.Views;

public partial class PersonalRemindersView : System.Windows.Controls.UserControl
{
    public PersonalRemindersView()
    {
        InitializeComponent();
        _ = new PersonalRecordTabs(CenterTabs, DetailTab, NotificationsList, CloseDetail);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFilters();
    private void OnFilterToggle(object sender, RoutedEventArgs e) => UpdateFilters();

    private void UpdateFilters()
    {
        if (FiltersPanel is null) return;
        var compact = ActualHeight < 470;
        FiltersToggle.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        FiltersPanel.Visibility = !compact || FiltersToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnResetFilters(object sender, RoutedEventArgs e) => (DataContext as PersonalPlanningViewModel)?.ResetNotificationFilters();
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not PersonalPlanningViewModel model) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        { CenterTabs.SelectedIndex = 0; CenterTabs.UpdateLayout(); NotificationSearch.Focus(); NotificationSearch.SelectAll(); e.Handled = true; }
        if (!NotificationSearch.IsKeyboardFocusWithin) return;
        if (e.Key == Key.Escape) { model.ResetNotificationFilters(); e.Handled = true; }
        else if (e.Key == Key.Down && model.VisibleNotifications.Count > 0)
        {
            NotificationsList.SelectedIndex = Math.Max(0, NotificationsList.SelectedIndex);
            NotificationsList.ScrollIntoView(NotificationsList.SelectedItem); NotificationsList.UpdateLayout();
            (NotificationsList.ItemContainerGenerator.ContainerFromItem(NotificationsList.SelectedItem) as ListBoxItem)?.Focus(); e.Handled = true;
        }
    }
}
