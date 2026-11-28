using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Task.Desktop.Views;

internal sealed class PersonalRecordTabs
{
    private readonly TabControl _tabs;
    private readonly TabItem _detail;
    private readonly ListBox _list;

    public PersonalRecordTabs(TabControl tabs, TabItem detail, ListBox list, Button close, Action? openRow = null, Action? closed = null)
    {
        _tabs = tabs;
        _detail = detail;
        _list = list;

        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source
                && ItemsControl.ContainerFromElement(list, source) is ListBoxItem { IsSelected: true })
            {
                openRow?.Invoke();
                Open();
                e.Handled = true;
            }
        };
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || list.SelectedItem is null) return;
            openRow?.Invoke();
            Open();
            e.Handled = true;
        };
        close.Click += (_, _) => { Close(); closed?.Invoke(); };
        detail.IsEnabledChanged += (_, _) =>
        {
            if (!detail.IsEnabled && detail.Visibility == Visibility.Visible) Close();
        };
    }

    public void Open()
    {
        if (!_detail.IsEnabled) return;
        _detail.Visibility = Visibility.Visible;
        _tabs.SelectedItem = _detail;
        _detail.Focus();
    }

    private void Close()
    {
        var wasSelected = _detail.IsSelected;
        if (wasSelected) _tabs.SelectedIndex = 0;
        _detail.Visibility = Visibility.Collapsed;
        if (wasSelected) _list.Focus();
    }
}
