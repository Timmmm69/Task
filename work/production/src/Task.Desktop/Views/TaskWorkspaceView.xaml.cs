using System.Windows;
using System.Windows.Controls;
using Task.Desktop.Controls;
using Task.Desktop.ViewModels;
namespace Task.Desktop.Views;

public partial class TaskWorkspaceView : UserControl
{
    private async void OpenParty(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is System.Windows.FrameworkElement { Tag: Guid id }) await PartyWindow.OpenAsync(this, id);
    }

    public TaskWorkspaceView() => InitializeComponent();

    private async void OnTrashSubtask(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TaskWorkspaceItem row } ||
            Window.GetWindow(this) is not { DataContext: MainWindowViewModel { Tasks: { } tasks } } window) return;
        var version = await tasks.TrashSubtaskAsync(row);
        if (version is null) return;
        QuickDeleteNotice.Show(window, "Подзадача удалена", async () =>
        {
            if (!await tasks.RestoreTrashedTaskAsync(row.Id, version.Value))
                throw new InvalidOperationException("Не удалось восстановить подзадачу.");
            if (tasks.Workspace is { } current) await current.LoadAsync();
        });
    }
}
