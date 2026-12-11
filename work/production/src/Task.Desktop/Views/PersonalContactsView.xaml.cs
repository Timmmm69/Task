using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Task.Desktop.Personal;
using Task.Desktop.Controls;

namespace Task.Desktop.Views;

public partial class PersonalContactsView : UserControl
{
    private readonly PersonalRecordTabs _records;

    public PersonalContactsView()
    {
        InitializeComponent();
        _records = new(CenterTabs, DetailTab, ContactsList, CloseDetail, EndCreate, EndCreate);
        IsVisibleChanged += (_, _) => { if (IsVisible) Model?.ActivateContactsBrowser(); };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is PersonalWorkspaceViewModel old) old.OpenObjectRequested -= OnOpenObject;
            if (Model is { } model)
            {
                model.OpenObjectRequested += OnOpenObject;
                if (IsVisible) model.ActivateContactsBrowser();
            }
        };
    }

    private PersonalWorkspaceViewModel? Model => DataContext as PersonalWorkspaceViewModel;

    private void EndCreate()
    {
        if (Model is { } model) model.IsContactCreating = false;
    }

    private void OnOpenObject(string type, Guid id)
    {
        if (type == "contact" && Model?.ContactSelection?.Id == id)
        {
            EndCreate();
            _records.Open();
        }
    }

    private void OnReset(object sender, RoutedEventArgs e) => Model?.ResetContactFilters();
    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model) return;
        await model.Hub.RefreshCommand.ExecuteAsync();
        model.ActivateContactsBrowser();
    }
    private void OnNew(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model) return;
        model.IsContactCreating = true;
        _records.Open();
        DetailsScroll.ScrollToTop(); NewFirstName.BringIntoView(); NewFirstName.Focus();
    }
    private async void OnCreate(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model || !model.Hub.CreateContactCommand.CanExecute(null)) return;
        var existingIds = model.Hub.Contacts.Select(c => c.Id).ToHashSet();
        await model.Hub.CreateContactCommand.ExecuteAsync();
        if (model.Hub.Contacts.FirstOrDefault(c => !existingIds.Contains(c.Id)) is not { } created) return;
        model.IsContactCreating = false;
        model.ResetContactFilters();
        model.ContactSelection = model.VisibleContacts.Single(c => c.Id == created.Id);
        ContactsList.ScrollIntoView(model.ContactSelection);
        _records.Open();
    }
    private async void OnEdit(object sender, RoutedEventArgs e)
    {
        if (Model is { ContactSelection: { } row } model && await PartyWindow.OpenAsync(this, row.Id))
            await model.Hub.RefreshCommand.ExecuteAsync();
    }
    private async void OnTrash(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model || sender is not FrameworkElement { DataContext: PersonalContactRow row }) return;
        model.ContactSelection = row;
        if (model.Selected is not { } item || item.Id != row.Id || !model.CanTrash) return;
        if (await model.QuickTrashSelectedAsync())
            QuickDeleteNotice.Show((FrameworkElement?)Window.GetWindow(this) ?? this, "Контрагент удалён", () => model.UndoTrashAsync(item.Id, item.Version + 1));
    }
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) { CenterTabs.SelectedIndex = 0; CenterTabs.UpdateLayout(); ContactSearch.Focus(); ContactSearch.SelectAll(); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N) { OnNew(sender, e); e.Handled = true; }
        else if (e.Key == Key.F5) { OnRefresh(sender, e); e.Handled = true; }
    }
}
