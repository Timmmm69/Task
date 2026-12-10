using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Task.Desktop.Modes;

public enum ApplicationMode { Personal, Corporate }

/// <summary>Non-secret preference, independent of credentials and server configuration.</summary>
public sealed class ApplicationModePreference(string directory)
{
    private readonly string _path = Path.Combine(directory, "application-preferences.json");
    private sealed record Preference(
        [property: JsonPropertyName("version")] int Version,
        [property: JsonPropertyName("mode")] string Mode);

    public ApplicationMode? Load()
    {
        try
        {
            var preference = JsonSerializer.Deserialize<Preference>(File.ReadAllBytes(_path));
            return preference?.Version == 1 ? preference.Mode switch
            {
                "Personal" => ApplicationMode.Personal,
                "Corporate" => ApplicationMode.Corporate,
                _ => null,
            } : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(ApplicationMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Directory.CreateDirectory(directory);
        var temporary = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new Preference(1, mode.ToString())));
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

internal interface IApplicationExecutionContext : IDisposable
{
    ApplicationMode Mode { get; }
    /// <summary>
    /// Raised when the context has reached a state that may become the next startup mode.
    /// Corporate startup delays this until a server and authenticated session are ready.
    /// </summary>
    event Action? ReadyToPersistMode;
    event Action? StartupCancelled;
    void SetModeTransitionPending(bool value);
    void Reactivate();
    global::System.Threading.Tasks.Task StartAsync();
    global::System.Threading.Tasks.Task<bool> PrepareSwitchAsync();
}

/// <summary>Only the chosen factory runs. No corporate services exist during Personal startup.</summary>
internal sealed class ApplicationModeLifecycle(
    ApplicationModePreference preference,
    Func<ApplicationMode, IApplicationExecutionContext> createContext,
    Action<Exception>? reportPreferenceFailure = null) : IDisposable
{
    private bool _transitioning;
    private bool _disposed;
    private IApplicationExecutionContext? _pending;
    private Action? _pendingCancelled;
    public IApplicationExecutionContext? Current { get; private set; }
    public bool IsTransitioning => _transitioning;

    public async global::System.Threading.Tasks.Task<bool> RestoreAsync()
    {
        var mode = preference.Load();
        return mode.HasValue && await SwitchAsync(mode.Value);
    }

    public async global::System.Threading.Tasks.Task<bool> SwitchAsync(ApplicationMode mode)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (_transitioning) return false;
        if (Current?.Mode == mode)
        {
            if (_pending is not null) RestorePendingContext(_pending);
            return true;
        }
        if (_pending?.Mode == mode) return true;
        _transitioning = true;
        IApplicationExecutionContext next;
        try
        {
            if (Current is not null && !await Current.PrepareSwitchAsync()) return false;
            if (_disposed) return false;
            next = createContext(mode);
            void Ready()
            {
                next.ReadyToPersistMode -= Ready;
                PersistWhenCurrent(next);
            }
            next.ReadyToPersistMode += Ready;
            if (Current is not null)
            {
                // Retain the old workspace until the destination actually opens.
                _pending = next;
                _pendingCancelled = () => RestorePendingContext(next);
                next.StartupCancelled += _pendingCancelled;
                Current.SetModeTransitionPending(true);
            }
            else
            {
                Current = next;
            }
        }
        finally { _transitioning = false; }
        // Startup may be waiting for a server. Switching away must remain possible;
        // disposing that context cancels its startup before another context runs.
        try
        {
            await next.StartAsync();
            return true;
        }
        catch
        {
            RestorePendingContext(next);
            throw;
        }
    }

    private void PersistWhenCurrent(IApplicationExecutionContext context)
    {
        // An obsolete corporate startup may finish after the user has returned to Personal.
        // Its success must never replace the user's later choice.
        if (_disposed || (!ReferenceEquals(_pending, context) && !ReferenceEquals(Current, context))) return;
        try
        {
            if (preference.Load() != context.Mode) preference.Save(context.Mode);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RestorePendingContext(context);
            if (reportPreferenceFailure is null) throw;
            reportPreferenceFailure(error);
            return;
        }
        if (ReferenceEquals(_pending, context))
        {
            var previous = Current;
            DetachPendingCancellation(context);
            _pending = null;
            previous?.Dispose();
            Current = context;
        }
    }

    private void RestorePendingContext(IApplicationExecutionContext context)
    {
        if (_disposed || !ReferenceEquals(_pending, context)) return;
        DetachPendingCancellation(context);
        _pending = null;
        context.Dispose();
        Current?.SetModeTransitionPending(false);
        Current?.Reactivate();
    }

    private void DetachPendingCancellation(IApplicationExecutionContext context)
    {
        if (_pendingCancelled is not null) context.StartupCancelled -= _pendingCancelled;
        _pendingCancelled = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_pending is not null)
        {
            DetachPendingCancellation(_pending);
            _pending.Dispose();
        }
        _pending = null;
        Current?.Dispose();
        Current = null;
    }
}
