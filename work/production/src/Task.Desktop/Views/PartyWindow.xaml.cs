using System.Windows;
using Task.Desktop.Personal;
using Task.Desktop.ViewModels;
using Task.Desktop.Work;

namespace Task.Desktop.Views;

public partial class PartyWindow : Window
{
    private readonly WorkHubViewModel _hub;
    private readonly DesktopContactDetails _original;
    private readonly CounterpartyDraft _draft;
    private bool _saving;

    private PartyWindow(WorkHubViewModel hub, DesktopContactDetails details)
    {
        InitializeComponent();
        _hub = hub;
        _original = details;
        _draft = new(details.Contact.Profile);
        Fields.DataContext = _draft;
        PartyName.MaxLength = details.Contact.Company is null ? 300 : 500;
        PartyName.Text = details.Contact.DisplayName;
        Notes.Text = details.Contact.Notes;
        Channels.Text = string.Join(Environment.NewLine, details.Channels.Select(c => c.Value)
            .Concat(details.Addresses.Select(a => a.FormattedAddress)));
        if (!hub.CanEditParty)
        {
            PartyName.IsReadOnly = Notes.IsReadOnly = true;
            Save.Visibility = Fields.Visibility = Visibility.Collapsed;
            Summary.DataContext = _draft;
            Summary.Visibility = Visibility.Visible;
            Feedback.Text = "Только чтение";
        }
        Closing += (_, args) => args.Cancel = _saving;
    }

    internal static async System.Threading.Tasks.Task<bool> OpenAsync(FrameworkElement source, Guid id)
    {
        var owner = GetWindow(source);
        var hub = owner?.DataContext switch
        {
            PersonalShellViewModel personal => personal.Workspace?.Hub,
            MainWindowViewModel corporate => corporate.WorkHub,
            PersonalWorkspaceViewModel workspace => workspace.Hub,
            _ => null
        };
        if (hub?.PartyClient is not { } client || owner is null) return false;
        try
        {
            var result = await client.GetPartyAsync(id, default);
            if (!owner.IsVisible || !ReferenceEquals(hub.PartyClient, client)) return false;
            if (result is DesktopWorkResult<DesktopContactDetails>.Succeeded { Value.Contact.LifecycleState: "active" } found)
            {
                var dialog = new PartyWindow(hub, found.Value) { Owner = owner, MaxHeight = SystemParameters.WorkArea.Height };
                return dialog.ShowDialog() == true;
            }
        }
        catch (Exception error) when (error is System.Net.Http.HttpRequestException or OperationCanceledException) { }
        if (owner.IsVisible) MessageBox.Show(owner, "Карточка недоступна. Проверьте подключение и права.", "Контрагент");
        return false;
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (_saving || !_hub.CanEditParty || _hub.PartyClient is not { } client) return;
        if (string.IsNullOrWhiteSpace(PartyName.Text)) { Feedback.Text = "Укажите название."; return; }
        try
        {
            var changed = _original.Contact with { DisplayName = PartyName.Text.Trim(), Notes = Notes.Text, Profile = _draft.Build() };
            _saving = true;
            Form.IsEnabled = Save.IsEnabled = false;
            var result = await client.UpdatePartyAsync(_original with { Contact = changed }, default);
            _saving = false;
            if (result is DesktopWorkResult<DesktopContactDetails>.Succeeded) { DialogResult = true; return; }
            Feedback.Text = result switch
            {
                DesktopWorkResult<DesktopContactDetails>.Conflict => "Карточка изменилась. Откройте её заново.",
                DesktopWorkResult<DesktopContactDetails>.ValidationFailure validation => validation.Message,
                _ => "Изменения не подтверждены. Проверьте подключение и права."
            };
        }
        catch (ArgumentException error) { Feedback.Text = error.Message; }
        catch (Exception) { Feedback.Text = "Не удалось сохранить изменения."; }
        finally { _saving = false; Form.IsEnabled = Save.IsEnabled = _hub.CanEditParty; }
    }
}
