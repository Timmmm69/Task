using System.Windows;
using Microsoft.Win32;

namespace Task.Desktop.Views;

internal static class AttachmentPicker
{
    internal static string[]? Pick(FrameworkElement owner, bool folders)
    {
        if (folders)
        {
            var picker = new OpenFolderDialog { Title = "Прикрепить папки", Multiselect = true, DereferenceLinks = false };
            return picker.ShowDialog(Window.GetWindow(owner)) == true ? picker.FolderNames : null;
        }
        var files = new OpenFileDialog { Title = "Прикрепить файлы", Multiselect = true, DereferenceLinks = false };
        return files.ShowDialog(Window.GetWindow(owner)) == true ? files.FileNames : null;
    }
}
