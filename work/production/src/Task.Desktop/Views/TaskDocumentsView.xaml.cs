using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Task.Desktop.ViewModels;

namespace Task.Desktop.Views;

public partial class TaskDocumentsView : UserControl
{
    private ExplorerDropOverlay? _overlay;
    private int _dragRevision;
    private CancellationTokenSource? _hover;
    private TaskDocumentsViewModel? Model => DataContext as TaskDocumentsViewModel;

    public TaskDocumentsView() => InitializeComponent();

    private void ShowMenu(object sender, RoutedEventArgs e)
    {
        Attach.ContextMenu.PlacementTarget = Attach;
        Attach.ContextMenu.IsOpen = true;
    }

    private void PickFiles(object sender, RoutedEventArgs e)
    {
        if (Model is not { CanAttachPaths: true } model) return;
        var dialog = new OpenFileDialog { Title = "Прикрепить файлы", Multiselect = true, DereferenceLinks = false };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true && Model == model)
            model.AttachPathsCommand.Execute(dialog.FileNames);
    }

    private void PickFolders(object sender, RoutedEventArgs e)
    {
        if (Model is not { CanAttachPaths: true } model) return;
        var dialog = new OpenFolderDialog { Title = "Прикрепить папки", Multiselect = true, DereferenceLinks = false };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true && Model == model)
            model.AttachPathsCommand.Execute(dialog.FolderNames);
    }

    private void ShowPath(object sender, RoutedEventArgs e)
    {
        CatalogForm.Visibility = Visibility.Collapsed;
        PathForm.Visibility = Visibility.Visible;
        PathInput.Focus();
    }

    private void ShowCatalog(object sender, RoutedEventArgs e)
    {
        PathForm.Visibility = Visibility.Collapsed;
        CatalogForm.Visibility = Visibility.Visible;
        CatalogQuery.Focus();
    }

    private void EditorKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !(PathForm.IsVisible || CatalogForm.IsVisible)) return;
        PathForm.Visibility = CatalogForm.Visibility = Visibility.Collapsed;
        Attach.Focus();
        e.Handled = true;
    }

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not ListBoxItem row) return;
        Model?.OpenCommand.Execute(row.DataContext);
        e.Handled = true;
    }

    private void RowKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Delete)) return;
        var command = e.Key == Key.Enter ? Model?.OpenCommand : Model?.RemoveCommand;
        command?.Execute(Rows.SelectedItem);
        e.Handled = true;
    }

    private async void ShowRowPath(object sender, RoutedEventArgs e)
    {
        var tip = (ToolTip)sender;
        if (tip.PlacementTarget is not FrameworkElement { DataContext: TaskDocument item } || Model is not { } model) return;
        _hover?.Cancel();
        using var hover = new CancellationTokenSource();
        _hover = hover;
        tip.Content = item.Name;
        try
        {
            var path = await model.GetVisiblePathAsync(item, hover.Token);
            if (tip.IsOpen && Model == model && !hover.IsCancellationRequested) tip.Content = path ?? item.Name;
        }
        catch (OperationCanceledException) when (hover.IsCancellationRequested) { }
        catch (Exception) { tip.Content = item.Name; }
        finally { if (_hover == hover) _hover = null; }
    }

    private void HideRowPath(object sender, RoutedEventArgs e)
    {
        _hover?.Cancel();
        ((ToolTip)sender).Content = null;
    }

    private DragDropEffects DropEffect(DragEventArgs e)
    {
        if (Model?.CanAttachPaths != true || !e.Data.GetDataPresent(DataFormats.FileDrop, false)) return DragDropEffects.None;
        return e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy;
    }

    private void DragOverArea(object sender, DragEventArgs e)
    {
        _dragRevision++;
        e.Effects = DropEffect(e);
        e.Handled = true;
        if (e.Effects == DragDropEffects.None) ClearOverlay();
        else if (_overlay is null && AdornerLayer.GetAdornerLayer(DropArea) is { } layer)
        {
            _overlay = new(DropArea) { Accepted = true, Message = "Отпустите, чтобы прикрепить", IsHitTestVisible = false };
            layer.Add(_overlay);
        }
    }

    private void LeaveArea(object sender, DragEventArgs e)
    {
        var revision = _dragRevision;
        Dispatcher.BeginInvoke(() => { if (revision == _dragRevision) ClearOverlay(); }, DispatcherPriority.Background);
    }

    private void DropPaths(object sender, DragEventArgs e)
    {
        ClearOverlay();
        e.Handled = true;
        e.Effects = DropEffect(e);
        if (e.Effects == DragDropEffects.None || Model is not { } model) return;
        try
        {
            if (e.Data.GetData(DataFormats.FileDrop, false) is string[] paths) model.AttachPathsCommand.Execute(paths);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            model.Message = "Не удалось прочитать выбор из Проводника. Выберите файлы или папки через «Прикрепить».";
        }
    }

    private void ClearOverlay()
    {
        if (_overlay is null) return;
        AdornerLayer.GetAdornerLayer(DropArea)?.Remove(_overlay);
        _overlay = null;
    }

    private void ContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _hover?.Cancel();
        ClearOverlay();
        if (PathForm is not null && CatalogForm is not null)
            PathForm.Visibility = CatalogForm.Visibility = Visibility.Collapsed;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _hover?.Cancel();
        ClearOverlay();
    }
}
