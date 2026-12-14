using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Views;

public partial class ProjectFilesView : UserControl
{
    public ProjectFilesView() => InitializeComponent();
    private ProjectFilesViewModel? Model => DataContext as ProjectFilesViewModel;

    private void ShowMenu(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.IsOpen = true;
    }

    private void PickFiles(object sender, RoutedEventArgs e) => Pick(false);
    private void PickFolders(object sender, RoutedEventArgs e) => Pick(true);
    private void Pick(bool folders)
    {
        if (Model is not { CanAttachPaths: true } model) return;
        var project = model.CurrentProject;
        if (AttachmentPicker.Pick(this, folders) is { } paths && Model == model && project == model.CurrentProject)
            model.AttachPathsCommand.Execute(paths);
    }

    private void EnterPath(object sender, RoutedEventArgs e) => BeginInput();
    private void Rename(object sender, RoutedEventArgs e) => BeginInput(rename: true);
    private void Relocate(object sender, RoutedEventArgs e) => BeginInput(relocate: true);
    private void BeginInput(bool rename = false, bool relocate = false)
    {
        Model?.BeginInput(rename, relocate);
        Dispatcher.BeginInvoke(() => { if (Address.IsVisible) { Address.Focus(); Address.SelectAll(); EntryPanel.BringIntoView(); } });
    }
    private void Cancel(object sender, RoutedEventArgs e) => Model?.EndInput();
    private void InputKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Model?.EndInput();
        else if (e.Key == Key.Enter) Model?.SubmitCommand.Execute(null);
        else return;
        e.Handled = true;
    }
    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (Model is { } model && sender is ListBoxItem { DataContext: ProjectFileItem item } && ReferenceEquals(model.Selected, item))
            model.OpenCommand.Execute(null);
    }
    private void RowKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not ListBoxItem) return;
        Model?.OpenCommand.Execute(null);
        e.Handled = true;
    }
    private void DragPaths(object sender, DragEventArgs e)
    {
        e.Effects = Model?.CanAttachPaths == true && e.Data.GetDataPresent(DataFormats.FileDrop, false)
            ? e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }
    private void DropPaths(object sender, DragEventArgs e)
    {
        DragPaths(sender, e);
        if (e.Effects == DragDropEffects.None) return;
        try
        {
            if (e.Data.GetData(DataFormats.FileDrop, false) is string[] paths) Model?.AttachPathsCommand.Execute(paths);
        }
        catch (System.Runtime.InteropServices.COMException) { e.Effects = DragDropEffects.None; }
    }
}
