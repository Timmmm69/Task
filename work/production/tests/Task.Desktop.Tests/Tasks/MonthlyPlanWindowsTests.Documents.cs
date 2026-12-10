using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Task.Desktop.ViewModels;
using Task.Desktop.Views;

namespace Task.Desktop.Tests.TaskScreen;

public sealed partial class MonthlyPlanWindowsTests
{
    private const string Instruction = "Сверьте входящие данные и используйте рабочую папку.";
    private static readonly string[] Steps = ["Сверить данные", "Открыть рабочую папку"];

    private static async System.Threading.Tasks.Task ExerciseDocumentsAsync(Window window, MonthlyTasksViewModel plan,
        Func<TaskDocumentsViewModel> documents, Func<IReadOnlyList<TaskWorkspaceItem>> checklist,
        Action<string> setStep, Func<AsyncCommand> toggleStep, Action goToPlan,
        Action reopenCard, Func<bool> cardOpened, string root, string mode)
    {
        await WaitFor(() => documents()?.CanAddPath == true);
        foreach (var step in Steps)
        {
            var count = checklist().Count;
            setStep(step);
            await WaitFor(() => Find<Button>(window, "TaskChecklistAdd").IsEnabled);
            Invoke(Find<Button>(window, "TaskChecklistAdd"));
            await WaitFor(() => checklist().Count == count + 1);
        }
        await WaitFor(() => toggleStep().CanExecute(checklist()[0]));
        Assert.True(await toggleStep().ExecuteAsync(checklist()[0]));
        await WaitFor(() => checklist().FirstOrDefault()?.Completed == true);
        AssertChecklist(checklist());

        if (mode == "personal" && Environment.GetEnvironmentVariable("TASK_DOCUMENTS_OFFLINE_UNC") is { } unavailableShare)
        {
            Assert.True(await documents().AttachPathsCommand.ExecuteAsync(new[] { unavailableShare }));
            Assert.Empty(documents().Items);
            Assert.Contains("недоступен", documents().Message);
        }
        Directory.CreateDirectory(root);
        var unc = Environment.GetEnvironmentVariable("TASK_MONTHLY_DOCUMENTS_UNC_ROOT");
        var first = Directory.CreateDirectory(Path.Combine(unc is null ? root : Path.Combine(unc, mode), "Первая папка")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "Вторая папка")).FullName;
        var missing = Directory.CreateDirectory(Path.Combine(root, "Недоступная папка")).FullName;
        var file = Path.Combine(root, "Памятка.txt");
        File.WriteAllText(file, "Синтетический пример");
        var launch = Environment.GetEnvironmentVariable("TASK_MONTHLY_DOCUMENTS_LAUNCH") == "1";

        async System.Threading.Tasks.Task ShowAttachmentEditor(string option)
        {
            Invoke(Find<Button>(window, "TaskDocumentAttach"));
            await WaitFor(() => PresentationSource.CurrentSources.Cast<PresentationSource>()
                .Select(source => source.RootVisual).OfType<Visual>().SelectMany(Descendants)
                .OfType<ContextMenu>().Any(menu => menu.IsOpen));
            var menu = Assert.Single(PresentationSource.CurrentSources.Cast<PresentationSource>()
                .Select(source => source.RootVisual).OfType<Visual>().SelectMany(Descendants)
                .OfType<ContextMenu>(), menu => menu.IsOpen);
            var item = Assert.Single(menu.Items.OfType<MenuItem>(), candidate =>
                AutomationProperties.GetAutomationId(candidate) == option);
            ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }

        async System.Threading.Tasks.Task AddPath(string path)
        {
            await WaitFor(() => documents().CanAddPath && !documents().IsMutating);
            var count = documents().Items.Count;
            await ShowAttachmentEditor("TaskDocumentByPath");
            Find<TextBox>(window, "TaskDocumentPath").Text = path;
            Invoke(Find<Button>(window, "TaskDocumentLinkPath"));
            await WaitFor(() => documents().Items.Count == count + 1 && !documents().IsMutating);
        }

        var documentsView = Assert.Single(Descendants(window).OfType<TaskDocumentsView>());
        var dropArea = (FrameworkElement)documentsView.FindName("DropArea");
        dropArea.BringIntoView();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var dropData = new DataObject();
        dropData.SetData(DataFormats.FileDrop, new[] { first, file });
        var dragOver = Drag(dropData, dropArea, DragDrop.PreviewDragOverEvent);
        dropArea.RaiseEvent(dragOver);
        Assert.Equal(DragDropEffects.Link, dragOver.Effects);
        Assert.Single(AdornerLayer.GetAdornerLayer(dropArea).GetAdorners(dropArea));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture(window, $"{mode}-task-drop");
        var drop = Drag(dropData, dropArea, DragDrop.PreviewDropEvent);
        dropArea.RaiseEvent(drop);
        Assert.Equal(DragDropEffects.Link, drop.Effects);
        await WaitFor(() => documents().Items.Count == 2 && !documents().IsMutating);
        Assert.Null(AdornerLayer.GetAdornerLayer(dropArea).GetAdorners(dropArea));
        Assert.Equal(new[] { Path.GetFileName(first), Path.GetFileName(file) }.Order(),
            documents().Items.Select(item => item.Name).Order());
        var attachment = Assert.Single(documents().Items, item => item.Name == Path.GetFileName(file));
        Assert.Equal(file, await documents().GetVisiblePathAsync(attachment, default));
        Find<Button>(window, "TaskDocumentAttach").BringIntoView();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture(window, $"{mode}-task-attached");
        goToPlan();
        await WaitFor(() => !plan.IsLoading && plan.Rows.SingleOrDefault()?.HasFolders == true);
        var folder = Find<Button>(window, "MonthlyFolder");
        if (launch)
        {
            Invoke(folder);
            await WaitFor(() => plan.Message == "Папка открыта в Проводнике.");
        }
        reopenCard();
        await WaitFor(() => cardOpened() && documents()?.Items.Count == 2);
        AssertChecklist(checklist());

        await AddPath(missing);
        await AddPath(second);
        Directory.Delete(missing);
        var unavailable = Assert.Single(documents().Items, item => item.Name == Path.GetFileName(missing));
        Assert.True(await documents().OpenCommand.ExecuteAsync(unavailable));
        await WaitFor(() => documents().Message.Contains("недоступны", StringComparison.Ordinal));
        Assert.Contains(unavailable, documents().Items);

        var fileRow = Assert.Single(documents().Items, item => item.Name == Path.GetFileName(file));
        if (launch)
        {
            await documents().OpenCommand.ExecuteAsync(fileRow);
            Assert.Equal("Файл передан Windows для открытия.", documents().Message);
        }
        if (Environment.GetEnvironmentVariable("TASK_DOCUMENTS_TEST_NTFS_DENIAL") == "1")
        {
            var source = new FileInfo(file);
            var denied = source.GetAccessControl();
            using var identity = WindowsIdentity.GetCurrent();
            var rule = new FileSystemAccessRule(identity.User!, FileSystemRights.ReadData, AccessControlType.Deny);
            denied.AddAccessRule(rule);
            source.SetAccessControl(denied);
            try
            {
                Assert.True(await documents().OpenCommand.ExecuteAsync(fileRow));
                Assert.Contains("Windows запретила доступ", documents().Message);
            }
            finally
            {
                denied.RemoveAccessRuleSpecific(rule);
                source.SetAccessControl(denied);
            }
        }
        var movedFile = Path.Combine(root, "Памятка перенесена.txt");
        File.Move(file, movedFile);
        try
        {
            Assert.True(await documents().OpenCommand.ExecuteAsync(fileRow));
            Assert.Contains("недоступны", documents().Message);
            Assert.Contains(fileRow, documents().Items);
        }
        finally { File.Move(movedFile, file); }
        var unlink = Assert.Single(Descendants(window).OfType<global::Task.Desktop.Controls.QuickDeleteButton>(),
            button => Equals(button.DataContext, fileRow));
        Invoke(unlink);
        await WaitFor(() => documents().Items.Count == 3 && documents().CanAdd);
        var undo = Assert.Single(Descendants(window).OfType<Button>(), button => Equals(button.Content, "Отменить") && button.IsVisible);
        Invoke(undo);
        await WaitFor(() => documents().Items.Any(item => item.TargetId == fileRow.TargetId) && documents().CanRemove);
        var restored = documents().Items.Single(item => item.TargetId == fileRow.TargetId);
        Assert.True(await documents().RemoveCommand.ExecuteAsync(restored));
        await WaitFor(() => documents().Items.Count == 3 && documents().CanAdd);
        Assert.Equal("Синтетический пример", File.ReadAllText(file));

        await ShowAttachmentEditor("TaskDocumentFromCatalog");
        Find<TextBox>(window, "TaskDocumentQuery").Text = Path.GetFileName(file);
        Invoke(Find<Button>(window, "TaskDocumentSearch"));
        await WaitFor(() => documents().Choices.Any(choice => choice.Id == fileRow.TargetId));
        Find<ComboBox>(window, "TaskDocumentChoice").SelectedItem = Assert.Single(documents().Choices, choice => choice.Id == fileRow.TargetId);
        Invoke(Find<Button>(window, "TaskDocumentLink"));
        await WaitFor(() => documents().Items.Count == 4 && documents().CanAddPath);
        Assert.Equal(fileRow.TargetId, Assert.Single(documents().Items, item => item.Name == Path.GetFileName(file)).TargetId);

        await ShowAttachmentEditor("TaskDocumentByPath");
        Find<TextBox>(window, "TaskDocumentPath").Text = first;
        Invoke(Find<Button>(window, "TaskDocumentLinkPath"));
        await WaitFor(() => documents().Message == "Эта ссылка уже есть у задачи.");
        Assert.Equal(4, documents().Items.Count);
        Find<TextBox>(window, "TaskDocumentPath").Text = "";
        Assert.Single(Descendants(window).OfType<ListBoxItem>(), item => item.IsVisible && Equals(item.DataContext, unavailable));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture(window, $"{mode}-task-documents");

        goToPlan();
        await WaitFor(() => !plan.IsLoading && plan.Rows.SingleOrDefault()?.HasFolders == true);
        Invoke(Find<Button>(window, "MonthlyFolder"));
        await WaitFor(() => plan.FolderChoices.Count == 2);
        var menu = Assert.Single(PresentationSource.CurrentSources.Cast<PresentationSource>()
            .Select(source => source.RootVisual).OfType<Visual>().SelectMany(Descendants).OfType<ContextMenu>(), control => control.IsOpen);
        Assert.Equal(new[] { Path.GetFileName(second), Path.GetFileName(first) }.Order(),
            menu.Items.OfType<MenuItem>().Select(item => ((TextBlock)item.Header).Text).Order());
        if (launch)
        {
            var item = (MenuItem)menu.Items[0];
            ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke();
            await WaitFor(() => plan.Message == "Папка открыта в Проводнике.");
        }
        menu.IsOpen = false;
        Capture(window, $"{mode}-monthly-folder-action");
        reopenCard();
        await WaitFor(() => cardOpened() && documents()?.Items.Count == 4);
    }

    private static void AssertNoFolderAction(Window window) =>
        Assert.DoesNotContain(Descendants(window).OfType<Button>(), button =>
            button.IsVisible && AutomationProperties.GetAutomationId(button) == "MonthlyFolder");

    private static void AssertChecklist(IReadOnlyList<TaskWorkspaceItem> checklist)
    {
        Assert.Equal(Steps, checklist.Select(item => item.Text));
        Assert.True(checklist[0].Completed);
        Assert.False(checklist[1].Completed);
    }

    private static DragEventArgs Drag(IDataObject data, DependencyObject target, RoutedEvent routedEvent)
    {
        var constructor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(candidate => candidate.GetParameters().Length == 5);
        var args = (DragEventArgs)constructor.Invoke([data, DragDropKeyStates.LeftMouseButton,
            DragDropEffects.Copy | DragDropEffects.Link, target, new Point(20, 20)]);
        args.RoutedEvent = routedEvent;
        return args;
    }
}
