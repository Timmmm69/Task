using System.IO;

namespace Task.Desktop.Infrastructure;

internal sealed class WindowClosePreference(string directory)
{
    internal static WindowClosePreference Current => new(App.GetDesktopDataDirectory());
    private readonly string _path = Path.Combine(directory, "window-close-action");

    internal bool ExitOnClose()
    {
        try { return File.ReadAllText(_path) == "exit"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    internal void Save(bool exit)
    {
        Directory.CreateDirectory(directory);
        var temporary = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, exit ? "exit" : "tray");
            File.Move(temporary, _path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
