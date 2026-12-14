using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using Task.Application.Inventory;
using Async = System.Threading.Tasks;

namespace Task.Desktop.Inventory;

public partial class InventoryView : UserControl
{
    private const string Page = "https://inventory.vorava.local/materials.html";
    private const string Resource = "Task.Desktop.Inventory.MaterialInventory.html";
    private const int MaxMessageLength = 32 * 1024 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(45);
    private static readonly Regex ExportName = new(@"\A(?:sklad-backup-\d{4}-\d{2}-\d{2}\.json|sklad-ostatki-\d{4}-\d{2}-\d{2}\.csv)\z", RegexOptions.CultureInvariant);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _watchdog = new() { Interval = TimeSpan.FromSeconds(3) };
    private WebView2CompositionControl? _browser;
    private CoreWebView2? _core;
    private Window? _window;
    private HwndSource? _windowSource;
    private TaskCompletionSource? _operation;
    private JsonElement? _clientState;
    private string? _pageId;
    private DateTimeOffset _nextProbe;
    private DateTimeOffset? _replyDeadline;
    private int _attempts;
    private long _probe;
    private bool _closed;
    private bool _recovering;
    private bool _unconfirmed;
    private bool _pageHasSnapshot;

    internal bool HasPendingOperation => _operation is not null || _unconfirmed;
    internal bool HasUnsavedDraft { get; private set; }
    private bool CanDisplay => !_closed && IsLoaded && IsVisible && _window?.WindowState != WindowState.Minimized;

    public InventoryView()
    {
        InitializeComponent();
        _watchdog.Tick += (_, _) =>
        {
            if (!CanDisplay || _recovering) return;
            var now = DateTimeOffset.UtcNow;
            if (_replyDeadline is { } deadline && now >= deadline) Fail("page response timed out");
            else if (_pageId is not null && _replyDeadline is null && now >= _nextProbe) Probe(refresh: false);
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        _window = Window.GetWindow(this);
        if (_window is not null) _window.StateChanged += WindowStateChanged;
        _windowSource = PresentationSource.FromVisual(this) as HwndSource;
        _windowSource?.AddHook(OnWindowMessage);
        ResumeView();
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => ResumeView();
    private void WindowStateChanged(object? sender, EventArgs e) => ResumeView();

    private void ResumeView()
    {
        if (!CanDisplay)
        {
            _watchdog.Stop();
            return;
        }
        if (_recovering || _attempts > 2) return;
        _watchdog.Start();
        if (_browser is null) _ = OpenAsync();
        else if (_pageId is not null) Probe(refresh: true);
        else _replyDeadline = DateTimeOffset.UtcNow + RequestTimeout;
    }

    private void OnRetry(object sender, RoutedEventArgs e)
    {
        if (_recovering) return;
        _attempts = 0;
        Fail("manual retry");
    }

    private async Async.Task OpenAsync()
    {
        if (!CanDisplay || _browser is not null || DataContext is not IDesktopInventoryClient) return;
        var browser = new WebView2CompositionControl();
        _browser = browser;
        _replyDeadline = DateTimeOffset.UtcNow + RequestTimeout;
        BrowserHost.Children.Add(browser);
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: WebViewDataDirectory());
            if (browser != _browser) return;
            await browser.EnsureCoreWebView2Async(environment);
            if (browser != _browser) return;
            _core = browser.CoreWebView2 ?? throw new InvalidOperationException("WebView2 is unavailable.");
            Configure(_core);
            _core.Navigate(Page);
        }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or COMException or InvalidOperationException
            or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (browser != _browser) return;
            Fail("initialization failed", error is WebView2RuntimeNotFoundException
                ? "Для вкладки «Материалы» нужен Microsoft Edge WebView2 Runtime." : null);
        }
    }

    private void Configure(CoreWebView2 core)
    {
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NavigationStarting += (_, a) =>
        {
            a.Cancel = !string.Equals(a.Uri, Page, StringComparison.Ordinal);
            if (!a.Cancel && ReferenceEquals(core, _core))
            {
                _pageId = null;
                _pageHasSnapshot = false;
            }
        };
        core.NavigationCompleted += OnNavigationCompleted;
        core.ProcessFailed += OnProcessFailed;
        core.FrameNavigationStarting += (_, a) => a.Cancel = true;
        core.NewWindowRequested += (_, a) => a.Handled = true;
        core.DownloadStarting += (_, a) => a.Cancel = true;
        core.PermissionRequested += (_, a) => a.State = CoreWebView2PermissionState.Deny;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += ServePage;
        core.WebMessageReceived += ReceiveMessage;
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (ReferenceEquals(sender, _core) && !args.IsSuccess) Fail($"navigation failed ({args.WebErrorStatus})");
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs args)
    {
        if (ReferenceEquals(sender, _core)) Fail($"process failed ({args.ProcessFailedKind}, {args.Reason})");
    }

    private void Fail(string reason, string? permanentError = null)
    {
        if (_closed || _recovering || !IsLoaded) return;
        Log(reason);
        _recovering = true;
        _watchdog.Stop();
        ++_attempts;
        if (permanentError is not null) _attempts = 3;
        var retry = _attempts <= 2;
        SetUnavailable(permanentError ?? (retry ? "Восстанавливаем материалы…"
            : "Не удалось восстановить материалы. Проверьте подключение и повторите попытку."), retry);
        // WebView2 callbacks must unwind before destroying their controller.
        _ = Dispatcher.InvokeAsync(async () =>
        {
            DisposeBrowser();
            if (retry) await Async.Task.Delay(TimeSpan.FromSeconds(1));
            _recovering = false;
            if (retry && CanDisplay) ResumeView();
        });
    }

    private static string WebViewDataDirectory() => Path.Combine(App.GetDesktopDataDirectory(), "InventoryWebView");

    private static void ServePage(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (sender is not CoreWebView2 core) return;
        var stream = e.ResourceContext == CoreWebView2WebResourceContext.Document && e.Request.Method == "GET" && e.Request.Uri == Page
            ? typeof(InventoryView).Assembly.GetManifestResourceStream(Resource) : null;
        e.Response = stream is null ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store")
            : core.Environment.CreateWebResourceResponse(stream, 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
    }

    private async void ReceiveMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closed || sender is not CoreWebView2 core || !ReferenceEquals(_core, core) || _recovering) return;
        BrowserRequest? request;
        try
        {
            if (e.Source != Page) return;
            var json = e.WebMessageAsJson;
            if (json.Length > MaxMessageLength || TryHandlePageMessage(json)) return;
            request = JsonSerializer.Deserialize<BrowserRequest>(json, InventoryJson.Options);
        }
        catch (JsonException) { return; }
        catch (Exception error) when (error is COMException or InvalidOperationException) { Fail("bridge unavailable"); return; }
        if (request is null || request.Id < 1 || _pageId is null || request.PageId != _pageId ||
            DataContext is not IDesktopInventoryClient client) return;
        TaskCompletionSource? operation = null;
        var isWrite = request.Type == "apply";
        if (isWrite || request.Type == "save")
        {
            if (!_pageHasSnapshot || HasPendingOperation)
            {
                Send(new { request.Id, request.PageId, error = "Дождитесь завершения операции и обновите материалы.", reload = true });
                return;
            }
            _operation = operation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        object response;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(RequestTimeout);
            var token = timeout.Token;
            // A recovered page must read after an outstanding mutation has settled.
            if (request.Type == "read" && _operation is not null) await _operation.Task.WaitAsync(token);
            object result = request switch
            {
                { Type: "party", ContactId: { } id } => await OpenPartyAsync(client, id, token),
                { Type: "read" } => State(await client.ReadAsync(token), client),
                { Type: "apply", Command: { } command } => State(await client.ApplyAsync(command, token), client),
                { Type: "managers" } when client.IsCorporate => await client.ManagersAsync(token),
                { Type: "save", Filename: { } name, Content: { } text } => await SaveAsync(client, name, text, token),
                _ => throw new InventoryValidationException("Неизвестная команда склада.")
            };
            if (request.Type == "read" && ReferenceEquals(_core, core) && request.PageId == _pageId)
            {
                _unconfirmed = false;
                _pageHasSnapshot = true;
            }
            response = new { request.Id, request.PageId, result };
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
        {
            if (isWrite) _unconfirmed = true;
            Log("request timed out");
            response = new
            {
                request.Id,
                request.PageId,
                error = "Время ожидания ответа истекло. Обновите материалы.",
                reload = isWrite,
                unknown = isWrite
            };
        }
        catch (OperationCanceledException) { return; }
        catch (InventoryWriteUnconfirmedException error)
        {
            _unconfirmed = true;
            response = new { request.Id, request.PageId, error = error.Message, reload = true, unknown = true };
        }
        catch (InventoryConflictException error) { response = new { request.Id, pageId = request.PageId, error = error.Message, reload = true }; }
        catch (InventoryAccessException error) { response = new { request.Id, pageId = request.PageId, error = error.Message, reload = true, denied = true }; }
        catch (InventoryValidationException error) { response = new { request.Id, pageId = request.PageId, error = error.Message }; }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log("request failed", error);
            response = new { request.Id, pageId = request.PageId, error = "Не удалось прочитать или сохранить данные склада." };
        }
        finally
        {
            if (operation is not null)
            {
                _operation = null;
                operation.TrySetResult();
            }
        }
        if (ReferenceEquals(_core, core) && request.PageId == _pageId) Send(response);
    }

    private bool TryHandlePageMessage(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("type", out var type) || !root.TryGetProperty("pageId", out var page)) return true;
        var pageId = page.GetString();
        if (string.IsNullOrWhiteSpace(pageId)) return true;
        if (type.GetString() == "ready")
        {
            _pageId = pageId;
            Send(new { pageId, restoreState = _clientState });
            return true;
        }
        if (pageId != _pageId) return true;
        switch (type.GetString())
        {
            case "frame":
                if (!CanDisplay || !root.TryGetProperty("probe", out var probe) || probe.GetInt64() != _probe) return true;
                if (!root.TryGetProperty("visible", out var visible) || visible.ValueKind != JsonValueKind.True)
                {
                    Fail("inventory content not visible");
                    return true;
                }
                if (_pageHasSnapshot && (_browser is not { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 } ||
                    BrowserHost.ActualHeight <= 0 || BrowserHost.ActualWidth <= 0))
                {
                    Fail("inventory host not visible");
                    return true;
                }
                if (_pageHasSnapshot) _attempts = 0;
                _replyDeadline = null;
                return true;
            case "healthy":
                // A successful read need not mean the page is visible. Show the host
                // before requesting frames, also when recovering from a hidden tab.
                SetUnavailable(null);
                if (CanDisplay) Probe(refresh: false);
                return true;
            case "readFailed":
                Fail("inventory read failed");
                return true;
            case "activity":
                HasUnsavedDraft = root.TryGetProperty("dirty", out var dirty) && dirty.ValueKind == JsonValueKind.True;
                if (root.TryGetProperty("state", out var state)) _clientState = state.Clone();
                return true;
            default:
                return false;
        }
    }

    private void Probe(bool refresh)
    {
        _replyDeadline = DateTimeOffset.UtcNow.AddSeconds(8);
        _nextProbe = DateTimeOffset.UtcNow.AddMinutes(1);
        Send(new { pageId = _pageId, probe = ++_probe, refresh });
    }

    private void Send(object message)
    {
        try { _core?.PostWebMessageAsJson(JsonSerializer.Serialize(message, InventoryJson.Options)); }
        catch (Exception error) when (error is COMException or InvalidOperationException) { Fail("bridge delivery failed"); }
    }

    private async Async.Task<object> OpenPartyAsync(IDesktopInventoryClient client, Guid id, CancellationToken token)
    {
        var current = await client.ReadAsync(token);
        if (current.Details?.Suppliers.Any(s => s.ContactId == id && !s.Unavailable) != true)
            throw new InventoryValidationException("Поставщик недоступен.");
        // Unwind the WebView2 callback before entering a modal WPF message loop.
        await Dispatcher.Yield(DispatcherPriority.Normal);
        if (!_closed && ReferenceEquals(DataContext, client)) await Views.PartyWindow.OpenAsync(this, id);
        return State(await client.ReadAsync(_lifetime.Token), client);
    }

    private static object State(InventorySnapshot snapshot, IDesktopInventoryClient client) => new { snapshot, corporate = client.IsCorporate };

    private async Async.Task<bool> SaveAsync(IDesktopInventoryClient client, string filename, string content, CancellationToken token)
    {
        if (!ExportName.IsMatch(filename)) throw new InventoryValidationException("Недопустимый тип файла.");
        if (!(await client.ReadAsync(token)).CanManage) throw new InventoryAccessException("Право выгружать данные склада недоступно.");
        if (_closed || !IsVisible) return false;
        var picker = new SaveFileDialog { Filter = filename.EndsWith(".json", StringComparison.Ordinal) ? "Копия склада (*.json)|*.json" : "Остатки склада (*.csv)|*.csv", FileName = filename };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return false;
        var temporary = picker.FileName + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, content, token);
            File.Move(temporary, picker.FileName, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return true;
    }

    private IntPtr OnWindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Automatic wake (0x12) can precede the interactive resume notification (0x07).
        if (message == 0x0218 && wParam.ToInt64() is 0x12 or 0x07 or 0x06)
            _ = Dispatcher.InvokeAsync(ResumeView);
        return IntPtr.Zero;
    }

    private void SetUnavailable(string? message, bool recovering = false)
    {
        BrowserHost.Visibility = message is null ? Visibility.Visible : Visibility.Hidden;
        Unavailable.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        Retry.Visibility = recovering || message is null ? Visibility.Collapsed : Visibility.Visible;
        if (message is not null) UnavailableText.Text = message;
    }

    private void DisposeBrowser()
    {
        if (_operation is not null) _unconfirmed = true;
        _pageHasSnapshot = false;
        _replyDeadline = null;
        _core = null;
        _pageId = null;
        var browser = _browser;
        _browser = null;
        if (browser is null) return;
        BrowserHost.Children.Remove(browser);
        browser.Dispose();
    }

    private static void Log(string message, Exception? error = null)
    {
        try
        {
            var directory = Path.Combine(WebViewDataDirectory(), "Logs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "inventory-webview.log");
            if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.WriteAllText(path, string.Empty);
            File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {message}{(error is null ? string.Empty : $": {error.GetType().Name}")}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null) _window.StateChanged -= WindowStateChanged;
        _window = null;
        _windowSource?.RemoveHook(OnWindowMessage);
        _windowSource = null;
        _watchdog.Stop();
        DisposeBrowser();
    }

    internal void DisposeForApplicationExit()
    {
        if (_closed) return;
        _closed = true;
        _lifetime.Cancel();
        DisposeBrowser();
        _clientState = null;
        _lifetime.Dispose();
    }

    private sealed record BrowserRequest(int Id, string Type, string? PageId = null, InventoryCommand? Command = null, string? Filename = null, string? Content = null, Guid? ContactId = null);
}
