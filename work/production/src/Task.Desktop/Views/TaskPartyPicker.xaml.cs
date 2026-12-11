using System.Windows;
using System.Windows.Controls;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Views;

public partial class TaskPartyPicker : UserControl
{
    public TaskPartyPicker() => InitializeComponent();
    private async void Open(object sender, RoutedEventArgs e)
    {
        if (DataContext is TaskCardEditor { Counterparty.Id: { } id }) await PartyWindow.OpenAsync(this, id);
    }
    private void Detach(object sender, RoutedEventArgs e) => Picker.SelectedIndex = 0;
}
