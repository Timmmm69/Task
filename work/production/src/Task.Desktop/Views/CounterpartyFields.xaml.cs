using System.Windows;
using System.Windows.Controls;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Views;

public partial class CounterpartyFields : UserControl
{
    public CounterpartyFields() => InitializeComponent();

    private void AddAgreement(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CounterpartyDraft draft) return;
        draft.Agreements.Add(new(new(Guid.NewGuid())) { Expanded = true });
        Dispatcher.InvokeAsync(() => ((Button)sender).BringIntoView());
    }

    private void RemoveAgreement(object sender, RoutedEventArgs e)
    {
        if (DataContext is CounterpartyDraft draft && sender is Button { DataContext: AgreementDraft row })
            draft.Agreements.Remove(row);
    }
}
