using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Task.Desktop.Personal;

namespace Task.Desktop.Views;

public partial class PersonalSearchView : UserControl
{
    public PersonalSearchView()
    {
        InitializeComponent();
        _ = new PersonalRecordTabs(CenterTabs, DetailTab, ResultsList, CloseDetail);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not PersonalSearchViewModel model) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { CenterTabs.SelectedIndex = 0; CenterTabs.UpdateLayout(); QueryInput.Focus(); QueryInput.SelectAll(); e.Handled = true; }
        if (!QueryInput.IsKeyboardFocusWithin) return;
        if (e.Key == Key.Enter) { model.SubmitCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Escape) { model.ClearCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Down && model.Results.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Max(0, ResultsList.SelectedIndex);
            ResultsList.ScrollIntoView(ResultsList.SelectedItem); ResultsList.UpdateLayout();
            (ResultsList.ItemContainerGenerator.ContainerFromItem(ResultsList.SelectedItem) as ListBoxItem)?.Focus(); e.Handled = true;
        }
    }
}
