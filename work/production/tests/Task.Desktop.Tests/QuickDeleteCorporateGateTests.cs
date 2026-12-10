using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Task.Desktop.Controls;
using Task.Desktop.ViewModels;
using Task.Desktop.Views;
using Task.Desktop.Work;

namespace Task.Desktop.Tests;

/// <summary>Acceptance gate for the rendered corporate interaction row: a 503 never removes it or offers Undo.</summary>
[Collection("CompletionWpfUi")]
public sealed class QuickDeleteCorporateGateTests
{
    [Fact]
    public async System.Threading.Tasks.Task CorporateInteractionRow_503KeepsClickedRowAndDoesNotOfferUndo()
    {
        await QuickDeleteTestWindow.RunAsync(async () =>
        {
            var client = new UnavailableInteractionClient();
            var first = client.NewInteraction("Связанная встреча", [Guid.NewGuid()]);
            var second = client.NewInteraction("Нельзя удалить при 503", []);
            client.Items = [first, second];
            using var model = new InteractionsViewModel(client, () => true, () => true, () => true, () => true, () => true);
            model.SetCounterparty(client.Counterparty);
            await model.RefreshCommand.ExecuteAsync();
            await model.OpenAsync(first.Id);

            var view = new InteractionsView { DataContext = model };
            var shell = new Grid();
            shell.Children.Add(view);
            var window = new Window
            {
                Content = shell,
                Width = 940,
                Height = 640,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
            };
            window.Show();
            await DrainAsync();
            window.UpdateLayout();

            var delete = Find<QuickDeleteButton>(window).Single(button => button.DataContext is DesktopInteraction item && item.Id == second.Id);
            delete.Focus();
            await System.Threading.Tasks.Task.Delay(160);
            await DrainAsync();
            Assert.True(delete.IsHitTestVisible);
            ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(delete).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            await DrainAsync();
            await System.Threading.Tasks.Task.Delay(80);

            Assert.Equal([(first.Id), second.Id], model.Items.Select(item => item.Id));
            Assert.Equal(first.Id, model.Details?.Id);
            Assert.True(client.LastTrash.HasValue);
            Assert.Equal((second.Id, second.Version, false), client.LastTrash.Value);
            Assert.Contains("не подтверждено", model.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Find<Button>(window), button => Equals(button.Content, "Отменить"));
            Capture(window, "corporate-interaction-503-keeps-row.png");
            window.Close();
        });
    }

    private sealed class UnavailableInteractionClient : IDesktopInteractionsClient
    {
        public InteractionCounterparty Counterparty { get; } = new(Guid.Parse("10000000-0000-0000-0000-000000000001"), "contact", "Анна Контрагент");
        public IReadOnlyList<DesktopInteraction> Items { get; set; } = [];
        public (Guid Id, long Version, bool Restore)? LastTrash { get; private set; }

        public DesktopInteraction NewInteraction(string subject, IReadOnlyList<Guid> participants) => new(
            Guid.NewGuid(), 3, Counterparty.Id, "meeting", new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero),
            subject, "Детали", "Следующий шаг", null, participants);
        public System.Threading.Tasks.Task<DesktopWorkResult<IReadOnlyList<DesktopInteraction>>> GetInteractionsAsync(string? cursor, CancellationToken cancellationToken = default) =>
            System.Threading.Tasks.Task.FromResult<DesktopWorkResult<IReadOnlyList<DesktopInteraction>>>(new DesktopWorkResult<IReadOnlyList<DesktopInteraction>>.Succeeded(Items));
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopInteraction>> GetInteractionAsync(Guid id, CancellationToken cancellationToken = default) =>
            System.Threading.Tasks.Task.FromResult<DesktopWorkResult<DesktopInteraction>>(new DesktopWorkResult<DesktopInteraction>.Succeeded(Items.Single(item => item.Id == id)));
        public System.Threading.Tasks.Task<DesktopWorkResult<DesktopInteraction>> SaveInteractionAsync(DesktopInteraction value, string? idempotencyKey, CancellationToken cancellationToken = default) =>
            System.Threading.Tasks.Task.FromResult<DesktopWorkResult<DesktopInteraction>>(new DesktopWorkResult<DesktopInteraction>.ServerUnavailable());
        public System.Threading.Tasks.Task<DesktopWorkResult<InteractionCounterparty>> GetInteractionCounterpartyAsync(Guid id, string type, CancellationToken cancellationToken = default) =>
            System.Threading.Tasks.Task.FromResult<DesktopWorkResult<InteractionCounterparty>>(id == Counterparty.Id && type == Counterparty.Type
                ? new DesktopWorkResult<InteractionCounterparty>.Succeeded(Counterparty)
                : new DesktopWorkResult<InteractionCounterparty>.NotFound());
        public System.Threading.Tasks.Task<DesktopWorkResult<bool>> ChangeInteractionTrashStateAsync(Guid id, long version, bool restore, CancellationToken cancellationToken = default)
        {
            LastTrash = (id, version, restore);
            return System.Threading.Tasks.Task.FromResult<DesktopWorkResult<bool>>(new DesktopWorkResult<bool>.ServerUnavailable());
        }
    }

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T result) yield return result;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    private static async System.Threading.Tasks.Task DrainAsync() =>
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);

    private static void Capture(Window window, string fileName)
    {
        var output = Environment.GetEnvironmentVariable("TASK_QUICK_DELETE_EVIDENCE");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, fileName));
        encoder.Save(stream);
    }

}
