using Task.Desktop.TaskApi;
using Task.Desktop.Work;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.ViewModels;

public sealed record TaskDocument(Guid Id, Guid TargetId, string Name, string? Type)
{
    public string? ItemType => Type;
    public bool IsFolder => Type == "virtual_folder";
    public string Kind => Type switch
    {
        "folder_reference" => "Папка",
        "file_reference" => "Файл",
        "virtual_folder" => "Раздел каталога",
        _ => ""
    };
    public bool CanOpen => Type is "file_reference" or "folder_reference" or null;
}

public sealed class TaskDocumentsViewModel : ViewModelBase, IDisposable, Controls.IQuickDeleteFeedback
{
    private readonly TaskDocumentAccess _documents;
    private readonly Func<Guid, bool, CancellationToken, System.Threading.Tasks.Task<bool>> _changeLink;
    private readonly Func<string, bool> _has;
    private readonly Func<bool> _canEdit;
    private readonly Func<bool> _isActiveTask;
    private IReadOnlyList<TaskDocument> _items = [];
    private IReadOnlyList<TaskChoice> _choices = [];
    private TaskChoice? _selected;
    private string _search = "", _path = "", _message = "";
    private bool _confirmed, _disposed;

    internal TaskDocumentsViewModel(Guid source, TaskDocumentAccess documents,
        Func<string, CancellationToken, System.Threading.Tasks.Task<IReadOnlyList<TaskChoice>?>> search,
        Func<Guid, bool, CancellationToken, System.Threading.Tasks.Task<bool>> changeLink,
        Func<string, bool> has, Func<bool> canEdit, Func<bool> isActiveTask, Func<AsyncTask>? refresh = null)
    {
        Source = source;
        _documents = documents;
        _changeLink = changeLink;
        _has = has;
        _canEdit = canEdit;
        _isActiveTask = isActiveTask;
        SearchCommand = new(async (_, token) =>
        {
            var options = await search(Search.Trim(), token);
            token.ThrowIfCancellationRequested();
            Selected = null;
            Choices = options ?? [];
            Message = options is null ? "Не удалось прочитать каталог. Проверьте права и подключение."
                : options.Count == 0 ? "Объекты каталога не найдены." : "";
        }, _ => CanAdd && !IsBusy);
        AddCommand = new(async (_, token) =>
        {
            if (await changeLink(Selected!.Id!.Value, true, token) && !_disposed)
            { Selected = null; Message = "Связь добавлена."; }
        }, _ => CanAdd && !IsBusy && Selected?.Id is { } id && Choices.Contains(Selected) && !Contains(id));
        AddPathCommand = new(async (_, token) =>
        {
            var entered = PathText;
            if (await AttachPathsAsync([entered.Trim()], token) && PathText == entered) PathText = "";
        }, _ => CanAttachPaths && !string.IsNullOrWhiteSpace(PathText));
        AttachPathsCommand = new(async (parameter, token) => await AttachPathsAsync((string[])parameter!, token),
            parameter => CanAttachPaths && parameter is string[] { Length: > 0 });
        RemoveCommand = new(async (parameter, token) =>
        {
            var item = (TaskDocument)parameter!;
            var report = Deleted;
            if (!await changeLink(item.Id, false, token)) return;
            Message = "Связь убрана.";
            if (has("ObjectLink.Create"))
                report?.Invoke(item.Type == "folder_reference" ? "Папка откреплена" : "Файл откреплён", async () =>
                {
                    await documents.RestoreAsync(new(item.Id, source, item.TargetId, "task_file"));
                    if (refresh != null) await refresh();
                });
        }, parameter => CanRemove && !IsBusy && parameter is TaskDocument item && Items.Contains(item));
        OpenCommand = new(async (parameter, token) =>
        {
            var item = (TaskDocument)parameter!;
            Message = "Проверяем доступ к пути…";
            var message = await documents.OpenAsync(source, item.TargetId, item.Type == "folder_reference", token);
            if (!_disposed && !token.IsCancellationRequested) Message = message;
        }, parameter => CanRead && Has("FileReference.Open") && !IsBusy && parameter is TaskDocument { CanOpen: true } item && Items.Contains(item));
        foreach (var command in Commands)
        {
            command.CanExecuteChanged += CommandStateChanged;
            command.ExecutionFailed += _ => Message = "Не удалось выполнить действие. Проверьте подключение и повторите попытку.";
        }
    }

    private async System.Threading.Tasks.Task<bool> AttachPathsAsync(string[] paths, CancellationToken token)
    {
        if (paths.Length > CatalogPathAddition.MaximumBatch)
        {
            Message = $"За один раз можно прикрепить до {CatalogPathAddition.MaximumBatch} объектов.";
            return false;
        }
        // Reuse a single catalog snapshot and create at most one reference per Windows path.
        var groups = paths.GroupBy(path => CatalogPathAddition.Normalize(path) ?? path, StringComparer.OrdinalIgnoreCase).ToArray();
        Message = "Прикрепляем…";
        var results = await _documents.AddPathsAsync(groups.Select(group => group.First()).ToArray(), () => CanAddPath, token);
        var added = 0;
        var existing = 0;
        var failures = new List<string>();
        foreach (var result in results)
        {
            token.ThrowIfCancellationRequested();
            if (result.Index == 0) { Message = result.Message; return false; }
            var count = groups[result.Index - 1].Count();
            string? failure = null;
            if (!result.HasLocation || result.ItemId is not { } id) failure = result.Message;
            else if (Contains(id)) existing += count;
            else if (!CanAddPath) failure = "Для привязки нужны права и подключение.";
            else if (await _changeLink(id, true, token)) { added++; existing += count - 1; }
            else failure = "Проверьте права, подключение и актуальность карточки.";
            if (failure is not null) failures.Add(paths.Length == 1 ? failure : $"{result.Name} — {failure}");
        }
        token.ThrowIfCancellationRequested();
        Message = paths.Length == 1 ? failures.FirstOrDefault() ?? (existing > 0 ? "Эта ссылка уже есть у задачи." : "Связь добавлена.")
            : $"Прикреплено: {added}. Уже в задаче: {existing}. Не прикреплено: {paths.Length - added - existing}."
                + (failures.Count == 0 ? "" : "\n" + string.Join("\n", failures.Take(3)) + (failures.Count > 3 ? $"\nЕщё ошибок: {failures.Count - 3}." : ""));
        return added > 0;
    }

    internal async System.Threading.Tasks.Task<string?> GetVisiblePathAsync(TaskDocument item, CancellationToken token)
    {
        bool MayShow() => CanRead && Has("FileReference.Open")
            && item.CanOpen && Items.Contains(item);
        if (!MayShow()) return null;
        var path = await _documents.VisiblePathAsync(Source, item.TargetId, token);
        return MayShow() ? path : null;
    }

    internal Guid Source { get; }
    public event Action<string, Func<AsyncTask>>? Deleted;
    public string? RemoveConfirmation => Has("ObjectLink.Create") ? null : "У вас нет прав на восстановление связи. Открепить объект?";
    public IReadOnlyList<TaskDocument> Items { get => _items; private set => SetProperty(ref _items, value); }
    public IReadOnlyList<TaskChoice> Choices { get => _choices; private set => SetProperty(ref _choices, value); }
    public TaskChoice? Selected { get => _selected; set { if (SetProperty(ref _selected, value)) AddCommand.RaiseCanExecuteChanged(); } }
    public string Search { get => _search; set => SetProperty(ref _search, value); }
    public string PathText { get => _path; set { if (SetProperty(ref _path, value)) AddPathCommand.RaiseCanExecuteChanged(); } }
    public string Message { get => _message; internal set => SetProperty(ref _message, value); }
    public bool CanRead => !_disposed && Has("ObjectLink.Read") && Has("FileCatalog.Read");
    public bool ShowLinkEditor => CanRead && Has("ObjectLink.Create") && _isActiveTask();
    public bool ShowPathEditor => ShowLinkEditor && Has("FileCatalog.Create") && Has("FileCatalog.Update") && Has("FileLocation.Update");
    public bool CanAdd => _confirmed && ShowLinkEditor && _canEdit();
    public bool CanAddPath => _confirmed && ShowPathEditor && _canEdit();
    public bool CanAttachPaths => CanAddPath && !IsBusy;
    public bool CanRemove => _confirmed && CanRead && Has("ObjectLink.Delete") && _canEdit();
    public bool HasItems => Items.Count > 0;
    public string EmptyText => !CanRead ? "Связи недоступны с текущими правами или без подключения."
        : !_confirmed ? "Загружаем связи…" : "Связанных файлов и папок пока нет.";
    internal bool HasDraft => Selected is not null || !string.IsNullOrWhiteSpace(PathText);
    internal bool IsMutating => AddCommand.IsExecuting || AddPathCommand.IsExecuting || AttachPathsCommand.IsExecuting || RemoveCommand.IsExecuting;
    private bool IsBusy => IsMutating || SearchCommand.IsExecuting || OpenCommand.IsExecuting;

    public AsyncCommand SearchCommand { get; }
    public AsyncCommand AddCommand { get; }
    public AsyncCommand AddPathCommand { get; }
    public AsyncCommand AttachPathsCommand { get; }
    public AsyncCommand RemoveCommand { get; }
    public AsyncCommand OpenCommand { get; }
    private AsyncCommand[] Commands => [SearchCommand, AddCommand, AddPathCommand, AttachPathsCommand, RemoveCommand, OpenCommand];

    private bool Has(string code) => _has(code);
    private bool Contains(Guid id) => Items.Any(item => item.TargetId == id);

    internal void CopyDrafts(TaskDocumentsViewModel other)
    {
        Search = other.Search;
        PathText = other.PathText;
        if (!CanRead) return;
        Choices = other.Choices;
        Selected = other.Selected;
    }

    internal void SetSnapshot(IReadOnlyList<TaskDocument> items)
    {
        _confirmed = CanRead;
        Items = CanRead ? items : [];
        if (Selected?.Id is { } id && Contains(id)) Selected = null;
        Notify();
    }

    internal void Invalidate()
    {
        foreach (var command in Commands) command.Cancel();
        _confirmed = false;
        Items = [];
        Choices = [];
        Selected = null;
        Message = "";
        Notify();
    }

    private void CommandStateChanged(object? sender, EventArgs args)
    {
        if (_notifying) return;
        OnPropertyChanged(nameof(IsMutating));
        Notify();
    }

    private bool _notifying;
    internal void Notify()
    {
        if (_notifying) return;
        _notifying = true;
        try
        {
            foreach (var name in new[] { nameof(ShowLinkEditor), nameof(ShowPathEditor), nameof(CanAdd), nameof(CanAddPath), nameof(CanAttachPaths), nameof(CanRemove), nameof(HasItems), nameof(EmptyText) })
                OnPropertyChanged(name);
            foreach (var command in Commands) command.RaiseCanExecuteChanged();
        }
        finally { _notifying = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var command in Commands)
        {
            command.CanExecuteChanged -= CommandStateChanged;
            command.Dispose();
        }
    }
}
