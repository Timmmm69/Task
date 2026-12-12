using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Views;

public partial class CounterpartyFields : UserControl
{
    public CounterpartyFields() => InitializeComponent();

    private void AddAgreement(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CounterpartyDraft draft) return;
        var row = new AgreementDraft(new(Guid.NewGuid())) { Expanded = true };
        draft.Agreements.Add(row);
        Dispatcher.InvokeAsync(() =>
        {
            if (Agreements.ItemContainerGenerator.ContainerFromItem(row) is FrameworkElement item)
                item.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void RemoveAgreement(object sender, RoutedEventArgs e)
    {
        if (DataContext is CounterpartyDraft draft && sender is Button { DataContext: AgreementDraft row })
            draft.Agreements.Remove(row);
    }
}
