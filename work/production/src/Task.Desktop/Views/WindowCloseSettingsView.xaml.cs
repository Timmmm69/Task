using System.IO;
using System.Windows;
using System.Windows.Controls;
using Task.Desktop.Infrastructure;

namespace Task.Desktop.Views;

public partial class WindowCloseSettingsView : UserControl
{
    private bool _loading;

    public WindowCloseSettingsView() => InitializeComponent();

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) LoadSelection();
    }

    private void LoadSelection()
    {
        _loading = true;
        try { ActionPicker.SelectedIndex = WindowClosePreference.Current.ExitOnClose() ? 1 : 0; }
        finally { _loading = false; }
    }

    private void OnActionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsVisible || ActionPicker.SelectedIndex < 0) return;
        try
        {
            WindowClosePreference.Current.Save(ActionPicker.SelectedIndex == 1);
            SaveError.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LoadSelection();
            SaveError.Visibility = Visibility.Visible;
        }
    }
}
