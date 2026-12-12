using System.IO;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Task.Desktop.Personal;
using Task.Desktop.Views;
using Task.Desktop.ViewModels;
using Task.Application.ProductData;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using Task.Application.Inventory;
using Task.Desktop.Inventory;
using Tasks = System.Threading.Tasks;

namespace Task.Desktop.Tests;

public sealed class CounterpartyWindowsTests
{
    [Fact]
    public async Tasks.Task DirectoryCardAndSupplierSelection()
    {
        if (Environment.GetEnvironmentVariable("TASK_COUNTERPARTY_UI_CHILD") != "1")
        {
            var start = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("vstest"); start.ArgumentList.Add(GetType().Assembly.Location);
            start.ArgumentList.Add("/TestCaseFilter:FullyQualifiedName=" + GetType().FullName + "." + nameof(DirectoryCardAndSupplierSelection));
            start.Environment["TASK_COUNTERPARTY_UI_CHILD"] = "1";
            using var process = System.Diagnostics.Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(300)); Assert.True(process.ExitCode == 0, await output + await errors); }
            finally { if (!process.HasExited) process.Kill(true); }
            return;
        }

        var completed = new Tasks.TaskCompletionSource(Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                Window? window = null;
                var directory = Path.Combine(Path.GetTempPath(), "Task-counterparty-ui", Guid.NewGuid().ToString("N"));
                try
                {
                    Environment.SetEnvironmentVariable("TASK_DESKTOP_DATA_DIRECTORY", directory);
                    var app = new App();
                    app.InitializeComponent();
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    using var store = new PersonalTaskStore(new(directory));
                    using var model = new PersonalWorkspaceViewModel(store);
                    model.Area = model.Areas.Single(x => x.Area == WorkHubArea.Contacts);
                    var view = new PersonalContactsView { DataContext = model };
                    window = new Window { Content = view, DataContext = model, Width = 1060, Height = 800, ShowInTaskbar = false };
                    window.Show();
                    await CheckCards(view, model, store);
                    var inventory = new InventoryView { DataContext = new PersonalInventoryClient(store, TimeProvider.System) };
                    window.Content = inventory;
                    try { await CheckSupplier(inventory); }
                    finally { inventory.DisposeForApplicationExit(); }
                    completed.TrySetResult();
                }
                catch (Exception error) { completed.TrySetException(error); }
                finally { window?.Close(); dispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(290));
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
    }

    private static async Tasks.Task CheckCards(PersonalContactsView view, PersonalWorkspaceViewModel model, PersonalTaskStore store)
    {
        var party = store.CreateContact("А1", null, "А1");
        store.SaveParty(party with
        {
            Profile = new()
            {
                FullName = "Унитарное предприятие А1",
                Activity = "Услуги связи",
                Phones = "+375 29 123-45-67, 150",
                TaxId = "001234567",
                Kind = CounterpartyKind.Organization,
                Payment = PaymentMethod.Transfer,
                City = "Минск",
                Agreements = [new(Guid.NewGuid(), "А/001-26", new(2026, 2, 1), Term: AgreementTerm.Indefinite,
                    Subject: "Мобильная связь", Person: "Анна", Phone: "150"),
                    new(Guid.NewGuid(), "М-24", new(2026, 5, 1), new(2027, 5, 1), AgreementTerm.Fixed, "1 год", Renewal.Provided, "Интернет")]
            }
        });
        foreach (var (name, activity) in new[] { ("Белинвестбанк", "Банковское обслуживание"), ("Белпочта", "Почтовые услуги"),
            ("МультиДент", "Стоматологическое оборудование") })
        {
            var item = store.CreateContact(name, null, name);
            store.SaveParty(item with { Profile = new() { Activity = activity } });
        }
        await model.Hub.RefreshCommand.ExecuteAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(4, view.ContactsList.Items.Count);
        Save(view, "directory.png");
        view.ContactSearch.Text = "связи";
        Assert.Single(model.VisibleContacts);
        view.ContactSearch.Clear();
        view.ContactsList.SelectedIndex = 0;
        view.DetailTab.Visibility = Visibility.Visible;
        view.CenterTabs.SelectedItem = view.DetailTab;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(party.Id, model.ContactSelection!.Id);
        var rows = Descendants<Expander>(view).Where(x => x.DataContext is AgreementDraft).ToList();
        Assert.Equal(2, rows.Count);
        Save(view, "card.png");
        foreach (var row in rows) row.IsExpanded = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Save(view, "agreements.png");
        var owner = Window.GetWindow(view)!;
        owner.Width = 800; owner.Height = 520;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.True(view.DetailsScroll.ExtentWidth <= view.DetailsScroll.ViewportWidth + 1);
        owner.Width = 1060; owner.Height = 800;

        var card = new TaskCardEditor(null, personal: true);
        card.SetOptions(System.Text.Json.Nodes.JsonNode.Parse($$"""{"counterparties":[{"id":"{{party.Id}}","name":"А1"}]}""")!.AsObject());
        var picker = new TaskPartyPicker { DataContext = card, Width = 350, VerticalAlignment = VerticalAlignment.Center };
        owner.Content = picker;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var input = Assert.IsType<TextBox>(picker.Picker.Template.FindName("PART_EditableTextBox", picker.Picker));
        Assert.True(input.IsVisible);
        input.Text = "А1";
        Assert.Equal(party.Id, card.Counterparty?.Id);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Save(owner, "picker.png");
        var inspect = Dispatcher.CurrentDispatcher.InvokeAsync(() =>
        {
            var dialog = Assert.Single(owner.OwnedWindows.OfType<PartyWindow>());
            try
            {
                Assert.Equal("А1", dialog.PartyName.Text);
                Assert.True(dialog.Save.IsEnabled);
                var draft = Assert.IsType<CounterpartyDraft>(dialog.Fields.DataContext);
                Assert.Equal(2, draft.Agreements.Count);
                var add = Descendants<Button>(dialog.Fields).Single(b => Equals(b.Content, "+ Добавить договор"));
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.UpdateLayout();
                Assert.Equal(3, draft.Agreements.Count);
                var added = Descendants<Expander>(dialog.Fields).Single(x => x.DataContext == draft.Agreements[2]);
                Assert.True(added.IsExpanded);
                Descendants<Button>(added).Single(b => Equals(b.Content, "Удалить договор"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, draft.Agreements.Count);
                var first = Descendants<Expander>(dialog.Fields).First(x => x.DataContext == draft.Agreements[0]);
                first.IsExpanded = true;
                dialog.UpdateLayout();
                Save(dialog, "edit.png");
                var scroll = Descendants<ScrollViewer>(dialog).First();
                scroll.ScrollToVerticalOffset(first.TranslatePoint(new Point(), dialog.Form).Y);
                dialog.UpdateLayout();
                Save(dialog, "edit-agreement.png");
                draft.License = "Л-01";
                dialog.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Descendants<Button>(picker).Single(b => Equals(b.Content, "Открыть")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await inspect;
        Assert.Equal("Л-01", store.Contacts().Single(x => x.Id == party.Id).Profile.License);
        Descendants<Button>(picker).Single(b => Equals(b.Content, "Открепить")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Null(card.Counterparty?.Id);
        Assert.Equal(4, store.Contacts().Count);
    }

    private static async Tasks.Task CheckSupplier(InventoryView view)
    {
        WebView2CompositionControl? Browser() => view.BrowserHost.Children.OfType<WebView2CompositionControl>().SingleOrDefault();
        for (var i = 0; i < 250; i++)
        {
            if (Browser()?.CoreWebView2 is { } core &&
                await core.ExecuteScriptAsync("document.body.classList.contains('can-manage')") == "true") break;
            await Tasks.Task.Delay(100);
        }
        var browser = Assert.IsType<WebView2CompositionControl>(Browser());
        async Tasks.Task Capture(string name)
        {
            if (Environment.GetEnvironmentVariable("TASK_CONTACT_CARD_EVIDENCE") is not { Length: > 0 } directory) return;
            await Tasks.Task.Delay(350);
            await using var output = File.Create(Path.Combine(directory, name));
            await browser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, output);
        }

        var selected = await browser.CoreWebView2.ExecuteScriptAsync("""
            (() => {
              document.querySelector('[data-action=open-receipt]').click();
              const search=document.querySelector('#supplierSearch');
              const open=document.querySelector('[data-action=view-selected]');
              if(!open.disabled) return false;
              search.value='связи';search.dispatchEvent(new Event('input',{bubbles:true}));
              const picker=document.querySelector('[data-draft-field=supplierId]');
              if(picker.options.length!==2) return false;
              picker.selectedIndex=1;picker.dispatchEvent(new Event('input',{bubbles:true}));
              const invoice=document.querySelector('[data-draft-field=invoice]');
              invoice.value='НК-12';invoice.dispatchEvent(new Event('input',{bubbles:true}));
              return !open.disabled && picker.selectedOptions[0].textContent.includes('А1');
            })()
            """);
        Assert.Equal("true", selected);
        await Capture("supplier.png");

        var owner = Window.GetWindow(view)!;
        await browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-action=view-selected]').click()");
        for (var i = 0; i < 100 && owner.OwnedWindows.Count == 0; i++) await Tasks.Task.Delay(50);
        var dialog = Assert.Single(owner.OwnedWindows.OfType<PartyWindow>());
        try
        {
            Assert.Equal("А1", dialog.PartyName.Text);
            Assert.Equal("Л-01", Assert.IsType<CounterpartyDraft>(dialog.Fields.DataContext).License);
        }
        finally { dialog.Close(); }
        for (var i = 0; i < 100; i++)
        {
            var restored = await browser.CoreWebView2.ExecuteScriptAsync("""
                document.activeElement.matches('[data-draft-field=supplierId]') &&
                document.activeElement.selectedOptions[0].textContent.includes('А1') &&
                document.querySelector('#supplierSearch').value==='связи' &&
                document.querySelector('[data-draft-field=invoice]').value==='НК-12'
                """);
            if (restored == "true") break;
            Assert.True(i < 99, "При возврате из карточки потеряны фокус, поставщик, поиск или номер накладной.");
            await Tasks.Task.Delay(50);
        }
        Assert.Equal("true", await browser.CoreWebView2.ExecuteScriptAsync("""
            (() => {
              document.querySelector('#modal [data-action=close-modal]').click();
              document.querySelector('[data-action=catalog-suppliers]').click();
              const search=document.querySelector('#catalogPartySearch');
              search.value='связи';search.dispatchEvent(new Event('input',{bubbles:true}));
              const rows=[...document.querySelectorAll('[data-party]')].filter(row=>row.style.display!=='none');
              return rows.length===1 && rows[0].textContent.includes('А1');
            })()
            """));
        await Capture("catalog.png");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
    {
        if (root is T item) yield return item;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static void Save(FrameworkElement view, string name)
    {
        if (Environment.GetEnvironmentVariable("TASK_CONTACT_CARD_EVIDENCE") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(directory, name));
        encoder.Save(file);
    }
}
