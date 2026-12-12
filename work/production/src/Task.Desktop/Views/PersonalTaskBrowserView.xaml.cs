using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Data;
using Task.Desktop.Personal;
using Task.Desktop.Controls;
namespace Task.Desktop.Views;

public partial class PersonalTaskBrowserView : UserControl
{
    private async void OpenParty(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is System.Windows.FrameworkElement { Tag: Guid id }) await PartyWindow.OpenAsync(this, id);
    }

    public PersonalTaskBrowserView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateInspectorLayout();
        BrowserList.SizeChanged += (_, _) =>
        {
            var compact = BrowserList.ActualWidth < 470;
            BrowserList.Tag = compact;
            PlanHeading.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        };
        Inspector.Expanded += (_, e) => { if (ReferenceEquals(e.OriginalSource, Inspector)) UpdateInspectorLayout(); };
        Inspector.Collapsed += (_, e) => { if (ReferenceEquals(e.OriginalSource, Inspector)) UpdateInspectorLayout(); };
    }

    private void UpdateInspectorLayout()
    {
        var narrow = ActualWidth < 850;
        // A short, stacked layout needs one scroll surface so the full card can be reached.
        if (narrow)
            BindingOperations.ClearBinding(BrowserLayout, HeightProperty);
        else if (!BindingOperations.IsDataBound(BrowserLayout, HeightProperty))
            BrowserLayout.SetBinding(HeightProperty, new Binding(nameof(ScrollViewer.ViewportHeight)) { Source = BrowserViewport });
        InspectorScroll.VerticalScrollBarVisibility = narrow ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        InspectorColumn.Width = new GridLength(narrow ? 0 : 340);
        InspectorRow.Height = narrow ? GridLength.Auto : new GridLength(0);
        BrowserGrid.RowDefinitions[0].Height = narrow ? new GridLength(220) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(Inspector, narrow ? 0 : 1);
        Grid.SetRow(Inspector, narrow ? 1 : 0);
        Inspector.Margin = narrow ? new Thickness(0, 12, 16, 0) : new Thickness(0);
    }
    internal void FocusSelection() { if (IsVisible && BrowserList.IsEnabled) BrowserList.Focus(); }
    internal void FocusDetails()
    {
        Inspector.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        Inspector.BringIntoView(new Rect(0, 0, 1, 32));
    }
    private async void OnTrash(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PersonalTasksViewModel model || model.Selected is not { } item || !model.TrashTaskCommand.CanExecute(null)) return;
        if (await model.QuickTrashSelectedTaskAsync())
            OfferUndo(model, item);
    }
    private async void OnTaskRowTrash(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PersonalTasksViewModel model || sender is not FrameworkElement { DataContext: PersonalTaskItem item }) return;
        if (await model.QuickTrashTaskAsync(item))
            OfferUndo(model, item);
    }

    private void OfferUndo(PersonalTasksViewModel model, PersonalTaskItem item)
    {
        QuickDeleteNotice.Show(this, "Задача удалена", async () =>
        {
            await model.UndoTrashAsync(item.Source.Id, item.Source.Version + 1);
            UiMotion.Restored(BrowserList, model.Items.FirstOrDefault(row => row.Source.Id == item.Source.Id));
        });
    }

    private void OnReset(object sender, RoutedEventArgs e) { if (DataContext is PersonalTasksViewModel model && model.CanSelectTask) model.ResetViewFilters(); }
}
