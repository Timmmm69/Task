using System.IO;
using System.Diagnostics;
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

public sealed class InventoryRecoveryWindowsTests
{
    [Fact]
    public async Tasks.Task RecoveryPreservesDraftsAndReconcilesCommittedWriteOnce()
    {
        if (Environment.GetEnvironmentVariable("TASK_INVENTORY_RECOVERY_CHILD") != "1")
        {
            var start = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("vstest"); start.ArgumentList.Add(GetType().Assembly.Location);
            start.ArgumentList.Add("/TestCaseFilter:FullyQualifiedName=" + GetType().FullName + "." + nameof(RecoveryPreservesDraftsAndReconcilesCommittedWriteOnce));
            start.Environment["TASK_INVENTORY_RECOVERY_CHILD"] = "1";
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
                var directory = Path.Combine(Path.GetTempPath(), "Task-inventory-recovery", Guid.NewGuid().ToString("N"));
                try
                {
                    Environment.SetEnvironmentVariable("TASK_DESKTOP_DATA_DIRECTORY", directory);
                    var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Task.Desktop;component/Resources/Theme.xaml", UriKind.Relative) });
                    var client = new FakeInventoryClient();
                    var view = new InventoryView { DataContext = client };
                    window = new Window { Content = view, Width = 900, Height = 700, ShowInTaskbar = false };
                    window.Show();
                    await CheckRecovery(window, view, client);
                    view.DisposeForApplicationExit();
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

    private static async Tasks.Task CheckRecovery(Window window, InventoryView view, FakeInventoryClient client)
    {
        WebView2CompositionControl? Browser() => view.BrowserHost.Children.OfType<WebView2CompositionControl>().SingleOrDefault();
        async Tasks.Task<bool> ScriptIsTrue(string expression)
        {
            if (Browser()?.CoreWebView2 is not { } core) return false;
            return await core.ExecuteScriptAsync(expression).WaitAsync(TimeSpan.FromSeconds(5)) == "true";
        }
        async Tasks.Task Run(string javascript)
        {
            var result = await Browser()!.CoreWebView2.ExecuteScriptAsync("(()=>{" + javascript + ";return true})()");
            Assert.Equal("true", result);
        }
        const string ready = "document.querySelector('#runtimeNotice')?.hidden === true && document.body.classList.contains('can-manage')";
        const string note = "document.querySelector('[data-draft-field=note]')?.value === 'черновик'";
        const string catalog = "document.querySelector('#catMatName')?.value === 'порошок'";
        await Wait("first snapshot", () => ScriptIsTrue(ready));
        var blank = Browser();
        await Run("""
            const field=document.querySelector('#materialSearch');
            field.value='тест'; field.dispatchEvent(new Event('input',{bubbles:true}));
            document.querySelector('[data-filter=attention]').click();
            """);
        // The renderer still handles messages, but the user has a blank page.
        await Run("document.querySelector('main').style.display='none'");
        view.Visibility = Visibility.Collapsed;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        view.Visibility = Visibility.Visible;
        await Wait("visible inventory and filters after blank page", async () =>
            Browser() != blank && await ScriptIsTrue(ready + " && document.querySelector('main').offsetHeight > 0 && document.querySelector('#materialSearch').value==='тест' && document.querySelector('[data-filter=attention]').classList.contains('active')"));
        await Run("""
            const field=document.querySelector('#materialSearch');
            field.value='';field.dispatchEvent(new Event('input',{bubbles:true}));
            document.querySelector('[data-filter=all]').click();
            """);
        window.Height = 330;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Run("window.scrollTo({top:60,behavior:'instant'})");
        await Wait("scroll down", () => ScriptIsTrue("window.scrollY > 40"));
        await Tasks.Task.Delay(250);
        var scrolled = Browser();
        window.Content = null;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.Content = view;
        await Wait("restore scroll after unloading", async () => Browser() != scrolled &&
            await ScriptIsTrue(ready + " && window.scrollY > 40"));
        window.Height = 700;
        var restored = Browser();
        for (var i = 0; i < 100; i++)
        {
            view.Visibility = Visibility.Collapsed;
            await Dispatcher.Yield(DispatcherPriority.Background);
            view.Visibility = Visibility.Visible;
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
        await Wait("rapid tab switches", () => ScriptIsTrue(ready));
        Assert.Same(restored, Browser());
        await Run("""
            document.querySelector('[data-action="open-receipt"]').click();
            const field = document.querySelector('[data-draft-field="note"]');
            field.value='черновик'; field.dispatchEvent(new Event('input',{bubbles:true}));
            """);
        await Wait("draft reported", () => Tasks.Task.FromResult(view.HasUnsavedDraft));
        var first = Browser()!;
        // Page.crash destroys the renderer that would normally answer the DevTools call.
        var crash = first.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.crash", "{}");
        _ = crash.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        await Wait("renderer restart and draft", async () => Browser() != first && await ScriptIsTrue(note));
        var second = Browser()!;
        // This browser process belongs exclusively to the unique test data directory.
        using (var browserProcess = Process.GetProcessById((int)second.CoreWebView2.BrowserProcessId))
            browserProcess.Kill();
        await Wait("browser restart and draft", async () => Browser() != second && await ScriptIsTrue(note));

        await Run("""
            document.querySelector('[data-action="close-modal"]').click();
            document.querySelector('#catalogButton').click();
            const field=document.querySelector('#catMatName'); field.value='порошок';
            field.dispatchEvent(new Event('input',{bubbles:true}));
            """);
        await Wait("catalog input delivered", () => Tasks.Task.FromResult(view.HasUnsavedDraft));
        // Leave the window idle. Only the periodic watchdog can detect the frozen page.
        var idle = Browser()!;
        await idle.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.setWebLifecycleState", """{"state":"frozen"}""");
        await Wait("idle watchdog restores frozen renderer and catalog draft",
            async () => Browser() != idle && await ScriptIsTrue(catalog), seconds: 100);
        var reads = client.ReadCalls;
        window.WindowState = WindowState.Minimized; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.WindowState = WindowState.Normal;
        await Wait("minimize and restore", async () => client.ReadCalls > reads && await ScriptIsTrue(catalog));
        reads = client.ReadCalls;
        window.Hide(); window.Show();
        await Wait("tray restore", async () => client.ReadCalls > reads && await ScriptIsTrue(catalog));
        var beforeUnload = Browser();
        window.Content = null; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.Content = view;
        await Wait("reload after unload", async () => Browser() != beforeUnload && await ScriptIsTrue(catalog));

        reads = client.ReadCalls;
        // Deliver PBT_APMRESUMEAUTOMATIC to this WPF test window alone.
        Assert.True(PostMessage(new WindowInteropHelper(window).Handle, 0x0218, new IntPtr(0x12), IntPtr.Zero));
        await Wait("Windows resume notification", async () => client.ReadCalls > reads && await ScriptIsTrue(catalog));
        client.FailReads = true;
        window.Hide(); window.Show();
        await Wait("bounded retries and fallback", () => Tasks.Task.FromResult(view.Retry.IsVisible && client.ReadCalls >= reads + 3));
        client.FailReads = false;
        view.Retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait("manual retry with draft", () => ScriptIsTrue(catalog));
        await Run("""document.querySelector('[data-action="close-modal"]').click()""");
        Tasks.Task SaveReceipt() => Run("""
            document.querySelector('[data-action="open-receipt"]').click();
            function set(selector,value){const el=document.querySelector(selector);el.value=value;el.dispatchEvent(new Event('input',{bubbles:true}));}
            set('[data-draft-field="supplierId"]','supplier');
            set('[data-row-field="materialId"]','material');
            set('[data-row-field="quantity"]','2');
            set('[data-row-field="unitPrice"]','3');
            document.querySelector('[data-action="save-operation"]').click();
            """);
        await SaveReceipt();
        await Wait("write in flight", () => Tasks.Task.FromResult(client.ApplyCalls == 1 && view.HasPendingOperation));
        await Wait("lost confirmation reconciled", async () => !view.HasPendingOperation && !view.HasUnsavedDraft &&
            await ScriptIsTrue("document.querySelector('#overlay').classList.contains('hidden')"), seconds: 65);
        Assert.Equal(1, client.ApplyCalls);
        Assert.Single(client.Stored.Data.Movements);
        Assert.Equal(2m, Assert.Single(InventoryAccounting.Calculate(client.Stored.Data).Stock).Quantity);

        client.Confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await SaveReceipt();
        await Wait("second receipt awaiting acknowledgement", () => Tasks.Task.FromResult(client.ApplyCalls == 2));
        var original = Browser()!;
        var interrupted = original.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.crash", "{}");
        _ = interrupted.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        await Wait("new renderer awaiting the earlier write", () => Tasks.Task.FromResult(
            Browser() is { CoreWebView2: not null } replacement && replacement != original && view.HasPendingOperation));
        client.Confirmation.SetResult();
        await Wait("new page reconciled acknowledged receipt", async () =>
            !view.HasPendingOperation && !view.HasUnsavedDraft && await ScriptIsTrue(ready));
        Assert.Equal(2, client.ApplyCalls);
        Assert.Equal(2, client.Stored.Data.Movements.Length);
        Assert.Equal(4m, Assert.Single(InventoryAccounting.Calculate(client.Stored.Data).Stock).Quantity);
    }

    private static async Tasks.Task Wait(string stage, Func<Tasks.Task<bool>> condition, int seconds = 25)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            try { if (await condition()) return; }
            catch (Exception error) when (error is COMException or InvalidOperationException) { }
            await Tasks.Task.Delay(75);
        }
        throw new TimeoutException("Inventory WebView2: " + stage);
    }

    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    private sealed class FakeInventoryClient : IDesktopInventoryClient
    {
        public StoredInventory Stored { get; private set; } = new(0, InventoryData.Empty() with
        {
            Materials = [new("material", "Перчатки", "шт.", 1)],
            Suppliers = [new("supplier", "Поставщик")],
        });
        public int ReadCalls { get; private set; }
        public int ApplyCalls { get; private set; }
        public bool FailReads { get; set; }
        public TaskCompletionSource? Confirmation { get; set; }
        public bool IsCorporate => false;
        public Tasks.Task<InventorySnapshot> ReadAsync(CancellationToken token)
        {
            ReadCalls++;
            if (FailReads) throw new IOException("Test read unavailable");
            return Tasks.Task.FromResult(Stored.Project(Guid.Empty, true));
        }

        public async Tasks.Task<InventorySnapshot> ApplyAsync(InventoryCommand command, CancellationToken token)
        {
            ApplyCalls++;
            var now = DateTimeOffset.Now;
            Stored = InventoryAccounting.Apply(Stored, command, DateOnly.FromDateTime(now.DateTime), now.ToUnixTimeMilliseconds());
            if (Confirmation is null) await Tasks.Task.Delay(Timeout.InfiniteTimeSpan, token);
            else await Confirmation.Task.WaitAsync(token);
            return Stored.Project(Guid.Empty, true);
        }
        public Tasks.Task<InventoryManager[]> ManagersAsync(CancellationToken token) => Tasks.Task.FromResult(Array.Empty<InventoryManager>());
    }
}
