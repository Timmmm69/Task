using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Resources;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Automation;
using Task.Desktop.Modes;
using Task.Desktop.Infrastructure;
using Task.Desktop.Personal;

namespace Task.Desktop.Tests;

/// <summary>Runs the actual WPF entry point in an isolated data directory.</summary>
public sealed class ApplicationModeStartupTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Task-mode-startup", Guid.NewGuid().ToString("N"));

    [Fact]
    public void DesktopIncludesTheApprovedVoravaDentResourcesAndExecutableMetadata()
    {
        var apphost = FileVersionInfo.GetVersionInfo(Path.Combine(AppContext.BaseDirectory, "Task.Desktop.exe"));
        Assert.Equal("Варава Дент", apphost.ProductName);
        Assert.Equal("Варава Дент", apphost.FileDescription);

        var resources = new ResourceManager("Task.Desktop.g", typeof(App).Assembly);
        using var logo = resources.GetStream("assets/voravadent.png");
        using var icon = resources.GetStream("assets/voravadent.ico");
        Assert.NotNull(logo);
        Assert.NotNull(icon);
        Assert.Equal("EED335E62E1C93A77D1C29D60617C59DD2F6C9FF9FE60B3FC2EA871181982F96", Convert.ToHexString(SHA256.HashData(logo)));
        Assert.Equal("56F2B72F0A4E511C4B12E972A7CED8E325C6B1593AB1FE810C573518A1994DF9", Convert.ToHexString(SHA256.HashData(icon)));
        Assert.Null(resources.GetStream("assets/task.ico"));
    }

    [Fact]
    public async global::System.Threading.Tasks.Task NoPreference_ActualStartupOpensSelector()
    {
        using var process = Launch();
        try { await AssertWindow(process, "Варава Дент — выбор режима"); }
        finally { Stop(process); }
    }

    [Fact]
    public async global::System.Threading.Tasks.Task Personal_ActualStartupNeverProbesServerOrReadsCorporateCredentials()
    {
        Directory.CreateDirectory(_directory);
        new ApplicationModePreference(_directory).Save(ApplicationMode.Personal);
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        var settingsPath = Path.Combine(_directory, "server-settings.json");
        var vaultPath = Path.Combine(_directory, "credentials.bin");
        var settings = $"{{\"version\":1,\"baseUrl\":\"https://127.0.0.1:{port}/\"}}";
        File.WriteAllText(settingsPath, settings);
        File.WriteAllBytes(vaultPath, [1, 2, 3, 4]);
        using var process = Launch();
        try
        {
            await AssertWindow(process, "Варава Дент — личное пространство");
            await global::System.Threading.Tasks.Task.Delay(200);
            Assert.False(server.Pending()); // No probe, login, restore or authenticated request.
            Assert.Equal(settings, File.ReadAllText(settingsPath));
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(vaultPath));
            Assert.Equal(ApplicationMode.Personal, new ApplicationModePreference(_directory).Load());
            Assert.Empty(Directory.GetFiles(_directory, "*.corrupt*"));
        }
        finally { Stop(process); }
    }

    [Fact]
    public async global::System.Threading.Tasks.Task Corporate_ActualStartupUsesExistingAuthenticationWindow()
    {
        new ApplicationModePreference(_directory).Save(ApplicationMode.Corporate);
        using var process = Launch();
        try
        {
            await AssertWindow(process, "Варава Дент — вход в пространство компании");
            Assert.True(process.CloseMainWindow());
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(0, process.ExitCode);
        }
        finally { Stop(process); }
    }

    [Fact]
    public async global::System.Threading.Tasks.Task Personal_ClosePreferenceSurvivesRestartAndReleasesOwnership()
    {
        new ApplicationModePreference(_directory).Save(ApplicationMode.Personal);
        var paths = new PersonalDataPaths(_directory);
        var preference = new WindowClosePreference(_directory);
        using (var process = Launch())
        {
            try
            {
                await AssertWindow(process, "Варава Дент — личное пространство");
                await OpenLocalSettings(process);
                var window = AutomationElement.FromHandle(process.MainWindowHandle);
                var background = await WaitFor(window, ByName("Оставить приложение в фоне", ControlType.Button),
                    requireInteractive: false);
                var trayAvailable = background.Current.IsEnabled;
                Assert.False(preference.ExitOnClose());
                Assert.True(process.CloseMainWindow());
                if (trayAvailable)
                {
                    var elapsed = Stopwatch.StartNew();
                    do
                    {
                        await global::System.Threading.Tasks.Task.Delay(50);
                        process.Refresh();
                    } while (!process.HasExited && process.MainWindowHandle != IntPtr.Zero && elapsed.Elapsed < TimeSpan.FromSeconds(10));
                    Assert.False(process.HasExited);
                    Assert.Equal(IntPtr.Zero, process.MainWindowHandle);
                    Assert.Throws<PersonalStoreBusyException>(() => PersonalStoreOwnership.Acquire(paths));
                    using var second = Launch();
                    try
                    {
                        await AssertWindow(second, "Варава Дент — восстановление личного пространства");
                        Assert.True(second.CloseMainWindow());
                        await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                        Assert.False(process.HasExited);
                    }
                    finally { Stop(second); }
                }
                else
                {
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.Equal(0, process.ExitCode);
                }
            }
            finally { Stop(process); }
        }

        for (var run = 0; run < 2; run++)
        {
            using var process = Launch();
            try
            {
                await AssertWindow(process, "Варава Дент — личное пространство");
                var picker = await OpenLocalSettings(process);
                if (run == 0)
                {
                    var dropdown = (ExpandCollapsePattern)picker.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                    dropdown.Expand();
                    var exit = await WaitFor(picker, ByName("Полностью закрывать приложение", ControlType.ListItem));
                    ((SelectionItemPattern)exit.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                    if (dropdown.Current.ExpandCollapseState == ExpandCollapseState.Expanded) dropdown.Collapse();
                    Assert.True(preference.ExitOnClose());
                }
                var selection = (SelectionPattern)picker.GetCurrentPattern(SelectionPattern.Pattern);
                Assert.Equal("Полностью закрывать приложение", Assert.Single(selection.Current.GetSelection()).Current.Name);
                Assert.True(process.CloseMainWindow());
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                Assert.Equal(0, process.ExitCode);
                using var owner = PersonalStoreOwnership.Acquire(paths);
                using var database = File.Open(paths.DatabasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            finally { Stop(process); }
        }
    }

    [Fact]
    public async global::System.Threading.Tasks.Task FailedFirstConnection_CancelReturnsToRunningPersonalWorkspace()
    {
        var preference = new ApplicationModePreference(_directory);
        preference.Save(ApplicationMode.Personal);
        using var process = Launch();
        try
        {
            await AssertWindow(process, "Варава Дент — личное пространство");
            var personal = AutomationElement.FromHandle(process.MainWindowHandle);
            await Invoke(personal, "SwitchModeButton");
            var selector = await WaitForWindow(process, "Варава Дент — выбор режима");
            await Invoke(selector, "SelectCorporateModeButton");
            var auth = await WaitForWindow(process, "Варава Дент — вход в пространство компании");
            var address = await WaitFor(auth, ById("ServerAddressTextBox"));
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            ((ValuePattern)address.GetCurrentPattern(ValuePattern.Pattern)).SetValue($"https://127.0.0.1:{port}");
            await Invoke(auth, "CheckServerConnectionButton");
            var error = await WaitFor(auth, ById("ServerSetupErrorText"));
            Assert.False(string.IsNullOrWhiteSpace(error.Current.Name));
            Assert.Equal(ApplicationMode.Personal, preference.Load());
            ((WindowPattern)auth.GetCurrentPattern(WindowPattern.Pattern)).Close();
            await WaitFor(personal, ById("SwitchModeButton"));
            Assert.False(process.HasExited);
            Assert.Equal(ApplicationMode.Personal, preference.Load());
            Assert.False(File.Exists(Path.Combine(_directory, "server-settings.json")));
        }
        finally { Stop(process); }
    }

    private static PropertyCondition ById(string id) => new(AutomationElement.AutomationIdProperty, id);

    private static AndCondition ByName(string name, ControlType controlType) => new(
        new PropertyCondition(AutomationElement.NameProperty, name),
        new PropertyCondition(AutomationElement.ControlTypeProperty, controlType));

    private static async global::System.Threading.Tasks.Task<AutomationElement> WaitForWindow(Process process, string title)
    {
        var elapsed = Stopwatch.StartNew();
        var processId = (uint)process.Id;
        var visibleTitles = new List<string>();
        while (!process.HasExited && elapsed.Elapsed < TimeSpan.FromSeconds(25))
        {
            visibleTitles.Clear();
            var match = IntPtr.Zero;
            // Owned WPF dialogs need not be direct children of the UI Automation desktop.
            _ = EnumWindows((handle, _) =>
            {
                GetWindowThreadProcessId(handle, out var ownerProcessId);
                if (ownerProcessId != processId || !IsWindowVisible(handle)) return true;

                var text = new StringBuilder(256);
                GetWindowText(handle, text, text.Capacity);
                var currentTitle = text.ToString();
                visibleTitles.Add(currentTitle);
                if (currentTitle != title) return true;
                match = handle;
                return false;
            }, IntPtr.Zero);
            if (match != IntPtr.Zero) return AutomationElement.FromHandle(match);
            await global::System.Threading.Tasks.Task.Delay(100);
        }
        throw new TimeoutException($"Window '{title}' did not appear in PID {processId}. Visible windows: {string.Join(", ", visibleTitles)}.");
    }

    private delegate bool EnumWindowsCallback(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr handle, StringBuilder text, int capacity);

    private static async global::System.Threading.Tasks.Task Invoke(AutomationElement owner, string id)
    {
        var button = await WaitFor(owner, ById(id));
        ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    [Fact]
    public async global::System.Threading.Tasks.Task Personal_PasswordGatesStartupAndManualUnlockPreservesDraft()
    {
        new ApplicationModePreference(_directory).Save(ApplicationMode.Personal);
        var paths = new PersonalDataPaths(_directory);
        const string password = "test-password";
        Assert.Null(new PersonalPassword(paths, TimeProvider.System).Change(null, password, password));
        using var process = Launch();
        try
        {
            var login = await WaitForWindow(process, "Личное пространство");
            await Submit(login, "wrong");
            await WaitFor(login, ByName("Неверный пароль.", ControlType.Text));
            Assert.False(File.Exists(paths.DatabasePath));
            await Submit(login, password);
            var window = await WaitForWindow(process, "Варава Дент — личное пространство");
            await SelectNavigation(window, "inbox");
            var capture = await WaitFor(window, ById("PersonalCaptureText"));
            var input = (ValuePattern)capture.GetCurrentPattern(ValuePattern.Pattern);
            input.SetValue("Черновик");
            await Invoke(window, "PersonalLockButton");
            await Submit(window, "wrong");
            await WaitFor(window, ByName("Неверный пароль.", ControlType.Text));
            Assert.True(capture.Current.IsOffscreen);
            await Submit(window, password);
            var restored = await WaitFor(window, ById("PersonalCaptureText"));
            Assert.Equal("Черновик", ((ValuePattern)restored.GetCurrentPattern(ValuePattern.Pattern)).Current.Value);
        }
        finally { Stop(process); }

        static async global::System.Threading.Tasks.Task Submit(AutomationElement owner, string value)
        {
            var field = await WaitFor(owner, ById("PersonalCurrentPassword"));
            Assert.True(field.Current.IsPassword);
            ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
            await Invoke(owner, "PersonalSubmitPassword");
        }
    }

    [Fact]
    public async global::System.Threading.Tasks.Task Personal_ExitCancelledKeepsUnsavedCapture()
    {
        new ApplicationModePreference(_directory).Save(ApplicationMode.Personal);
        new WindowClosePreference(_directory).Save(exit: true);
        using var process = Launch();
        try
        {
            await AssertWindow(process, "Варава Дент — личное пространство");
            var window = AutomationElement.FromHandle(process.MainWindowHandle);
            await SelectNavigation(window, "inbox");
            var capture = await WaitFor(window, ById("PersonalCaptureText"));
            var input = (ValuePattern)capture.GetCurrentPattern(ValuePattern.Pattern);
            input.SetValue("Черновик перед выходом");
            Assert.True(process.CloseMainWindow());
            var dialog = await WaitForWindow(process, "Несохранённые изменения");
            var cancel = await WaitFor(dialog, ByName("Отмена", ControlType.Button));
            ((InvokePattern)cancel.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            var restoredCapture = await WaitFor(window, ById("PersonalCaptureText"));
            var restoredInput = (ValuePattern)restoredCapture.GetCurrentPattern(ValuePattern.Pattern);
            Assert.Equal("Черновик перед выходом", restoredInput.Current.Value);
            restoredInput.SetValue("");
            Assert.True(process.CloseMainWindow());
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(0, process.ExitCode);
        }
        finally { Stop(process); }
    }

    private static async global::System.Threading.Tasks.Task<AutomationElement> OpenLocalSettings(Process process)
    {
        var window = AutomationElement.FromHandle(process.MainWindowHandle);
        await SelectNavigation(window, "settings");
        var tab = await WaitFor(window, ByName("Данные и фон", ControlType.TabItem));
        ((SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        return await WaitFor(window, ById("WindowCloseAction"));
    }

    private static async global::System.Threading.Tasks.Task SelectNavigation(AutomationElement window, string route)
    {
        var navigation = await WaitFor(window, ById("PersonalNavigationList"));
        var condition = ById($"Navigation_{route}");
        var item = await WaitFor(navigation, condition, requireInteractive: false);
        if (item.Current.IsOffscreen && item.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll))
            ((ScrollItemPattern)scroll).ScrollIntoView();
        item = await WaitFor(navigation, condition);
        ((SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
    }

    private static async global::System.Threading.Tasks.Task<AutomationElement> WaitFor(AutomationElement owner,
        Condition condition, bool requireInteractive = true)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(25))
        {
            var element = owner.FindFirst(TreeScope.Descendants, condition);
            if (element is not null && (!requireInteractive || element.Current.IsEnabled && !element.Current.IsOffscreen)) return element;
            await global::System.Threading.Tasks.Task.Delay(100);
        }
        throw new TimeoutException($"The requested control did not become interactive in {owner.Current.Name}.");
    }

    private Process Launch()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "Task.Desktop.exe");
        Assert.True(File.Exists(executable), $"Missing desktop apphost: {executable}");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
            CreateNoWindow = true,
        };
        start.Environment["TASK_DESKTOP_DATA_DIRECTORY"] = _directory;
        return Process.Start(start)!;
    }

    private static async global::System.Threading.Tasks.Task AssertWindow(Process process, string title)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(30))
        {
            Assert.False(process.HasExited, "Task exited before opening its selected context");
            process.Refresh();
            if (process.MainWindowTitle == title) return;
            await global::System.Threading.Tasks.Task.Delay(25);
        }
        Assert.Equal(title, process.MainWindowTitle);
    }

    private static void Stop(Process process)
    {
        if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }
}
