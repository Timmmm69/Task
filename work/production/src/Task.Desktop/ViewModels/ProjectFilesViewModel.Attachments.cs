using System.IO;
using Task.Desktop.Work;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.ViewModels;

public sealed partial class ProjectFilesViewModel
{
    internal static readonly string[] PersonalCapabilities =
    [
        "Project.Read", "Project.Update", "ObjectLink.Read", "ObjectLink.Create", "ObjectLink.Delete",
        "FileCatalog.Read", "FileCatalog.Create", "FileCatalog.Update", "FileLocation.Update", "FileReference.Open"
    ];

    private readonly IDesktopWorkApiClient? _work;
    private readonly TaskDocumentAccess? _documents;
    private ProjectFileItem? _editTarget;
    private string _input = "";
    private enum Entry { None, Add, Rename, Relocate }
    private Entry _entry;
    public AsyncCommand AttachPathsCommand { get; }
    public AsyncCommand SubmitCommand { get; }
    public AsyncCommand CopyCommand { get; }
    internal Guid? CurrentProject => _project?.Id;
    public bool IsWriting => AttachPathsCommand.IsExecuting || SubmitCommand.IsExecuting || AddCommand.IsExecuting || RemoveCommand.IsExecuting;
    private bool IsPersonal => _work is Personal.PersonalWorkClient;
    public bool HasSelection => ConfirmedSelection;
    public bool CanChoose => CanMutate("ObjectLink.Create");
    public bool CanEnter => _work is IProjectCatalog && CanMutate("ObjectLink.Create") && Has("FileCatalog.Create");
    public bool CanAttachPaths => CanEnter && Has("FileCatalog.Update") && Has("FileLocation.Update");
    public bool CanRename => _work is IProjectCatalog && CanMutate("FileCatalog.Update") && ConfirmedSelection && Selected!.CanOpen;
    public bool CanRelocate => CanRename && Has("FileLocation.Update") && Has("FileReference.Open") &&
        Selected?.Catalog?.ItemType is "file_reference" or "folder_reference";
    public bool HasInput => _entry != Entry.None;
    public string InputHint => _entry switch
    {
        Entry.Rename => "Новое название в каталоге. Изменится во всех связанных карточках.",
        Entry.Relocate => "Новый путь в каталоге. Изменится во всех связанных карточках.",
        _ => "Полный путь к файлу или папке либо адрес сайта (https://…)"
    };
    public string Input { get => _input; set { if (SetProperty(ref _input, value)) SubmitCommand.RaiseCanExecuteChanged(); } }
    private bool CanSubmit => _entry switch
    {
        Entry.Rename => CanRename && ReferenceEquals(_editTarget, Selected),
        Entry.Relocate => CanRelocate && ReferenceEquals(_editTarget, Selected),
        Entry.Add => CanEnter && (CanAttachPaths || ProjectWebLink.Parse(Input.Trim()) is not null),
        _ => false
    };

    internal void BeginInput(bool rename = false, bool relocate = false)
    {
        if (rename ? !CanRename : relocate ? !CanRelocate : !CanEnter) return;
        Choosing = false;
        _entry = rename ? Entry.Rename : relocate ? Entry.Relocate : Entry.Add;
        _editTarget = _entry == Entry.Add ? null : Selected;
        Input = rename ? Selected!.Title : "";
        Message = "";
        OnPropertyChanged(nameof(InputHint));
        OnPropertyChanged(nameof(HasInput));
        SubmitCommand.RaiseCanExecuteChanged();
    }

    internal void EndInput()
    {
        _entry = Entry.None;
        _editTarget = null;
        Input = "";
        OnPropertyChanged(nameof(HasInput));
    }

    private async AsyncTask SubmitAsync(object? _, CancellationToken ct)
    {
        var value = Input.Trim();
        if (_entry == Entry.Add && ProjectWebLink.Parse(value) is null)
        {
            await AttachAsync([value], ct);
            return;
        }

        var generation = _generation;
        var source = _project!.Id;
        using var mutation = _linkState.BeginMutation(source);
        if (mutation is null || _work is not IProjectCatalog editor) return;
        try
        {
            if (_entry == Entry.Add)
            {
                var address = ProjectWebLink.Parse(value)!;
                var catalog = await _work.GetCatalogAsync(ct);
                if (!Current(generation, ct)) return;
                if (catalog is not DesktopWorkResult<IReadOnlyList<DesktopCatalogItem>>.Succeeded all)
                { Message = "Не удалось проверить каталог. Обновите список."; return; }
                var target = all.Value.FirstOrDefault(row => row.ItemType == "web_link" && row.LifecycleState == "active"
                    && ProjectWebLink.Parse(row.WebUrl)?.AbsoluteUri == address.AbsoluteUri);
                if (target is null)
                {
                    var created = await _closeOperations.TrackAsync(() => editor.CreateWebsiteAsync(address, ct));
                    if (!Current(generation, ct)) return;
                    if (created is not DesktopWorkResult<DesktopCatalogItem>.Succeeded saved)
                    { Message = "Создание ссылки не подтверждено. Проверьте каталог."; return; }
                    target = saved.Value;
                }
                if (Items.Any(row => row.Link.TargetObjectId == target.Id))
                { Message = "Такая ссылка уже есть в проекте."; return; }
                await RunAsync(() => _links.AddLinkAsync(source, _linkState.Version, target.Id, "project_file", ct), true, ct);
                if (Current(generation, ct) && Items.Any(row => row.Link.TargetObjectId == target.Id)) EndInput();
                return;
            }
            var item = _editTarget!.Catalog!;
            var success = _entry == Entry.Rename
                ? value.Length <= 500 && await _closeOperations.TrackAsync(() => editor.RenameAsync(item.Id, item.Version, value, ct))
                    is DesktopWorkResult<DesktopCatalogItem>.Succeeded
                : await RelocateAsync(item, value, ct);
            if (!Current(generation, ct)) return;
            if (!success) { Message = "Изменение не подтверждено. Проверьте ввод, права и версию записи."; return; }
            EndInput();
            await RunAsync(() => _links.GetLinksAsync(source, ct), false, ct);
            if (Current(generation, ct) && _snapshot) Selected = Items.FirstOrDefault(row => row.Link.TargetObjectId == item.Id);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { if (Current(generation, ct)) Message = "Не удалось сохранить изменения. Обновите каталог."; }
    }

    private async System.Threading.Tasks.Task<bool> RelocateAsync(DesktopCatalogItem item, string value, CancellationToken ct)
    {
        if (CatalogPathAddition.Normalize(value) is not { } path) return false;
        var draft = await CatalogPathAddition.LocationAsync(_work!, path, ct);
        if (draft is null) return false;
        var attrs = await AsyncTask.Run(() => File.GetAttributes(path), ct);
        if (attrs.HasFlag(FileAttributes.ReparsePoint) || attrs.HasFlag(FileAttributes.Directory) != (item.ItemType == "folder_reference"))
            return false;
        ct.ThrowIfCancellationRequested();
        if (_work is IDesktopFileLocationsClient locations)
        {
            var result = await _resolve(item.Id, ct);
            ct.ThrowIfCancellationRequested();
            if (result is not DesktopWorkResult<DesktopFileLocation?>.Succeeded { Value: { CanOpenOnDevice: true, RawPath.Length: > 0 } old }) return false;
            return await _closeOperations.TrackAsync(() => locations.PatchLocationAsync(item.Id, item.Version, old.Id,
                draft with { IsPrimary = old.IsPrimary, Priority = old.Priority }, ct)) is DesktopWorkResult<bool>.Succeeded;
        }
        return await _closeOperations.TrackAsync(() => _work!.AddLocationAsync(item.Id, item.Version, path, ct))
            is DesktopWorkResult<bool>.Succeeded;
    }

    private async AsyncTask AttachAsync(string[] paths, CancellationToken ct)
    {
        var generation = _generation;
        var source = _project!.Id;
        using var mutation = _linkState.BeginMutation(source);
        if (mutation is null || _documents is null) return;
        bool Active() => Current(generation, ct) && _snapshot && _project?.Id == source;
        try
        {
            Message = "Прикрепляем…";
            var results = await _documents.AddPathsAsync(paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), Active, ct);
            var linked = Items.Select(row => row.Link.TargetObjectId).ToHashSet();
            DesktopWorkResult<DesktopObjectLinks>.Succeeded? latest = null;
            var added = 0;
            var duplicates = 0;
            string? failure = null;
            foreach (var result in results)
            {
                if (!Active()) return;
                if (!result.HasLocation || result.ItemId is not { } id) { failure ??= result.Message; continue; }
                if (linked.Contains(id)) { duplicates++; continue; }
                var response = await _closeOperations.TrackAsync(() =>
                    _links.AddLinkAsync(source, _linkState.Version, id, "project_file", ct));
                if (!Active()) return;
                if (response is not DesktopWorkResult<DesktopObjectLinks>.Succeeded confirmed) { Fail(response); return; }
                if (!_linkState.Confirm(source, confirmed.Value.SourceVersion))
                { Fail(new DesktopWorkResult<DesktopObjectLinks>.Conflict()); return; }
                latest = confirmed;
                if (!confirmed.Value.Items.Any(link => link.SourceObjectId == source && link.LinkType == "project_file" && link.TargetObjectId == id))
                { failure = "Связь не подтверждена. Обновите проект."; break; }
                linked.Add(id);
                added++;
            }
            if (!Active()) return;
            // Resolve names only once for the whole selection, using the last confirmed snapshot.
            if (latest is not null)
                await RunAsync(() => AsyncTask.FromResult<DesktopWorkResult<DesktopObjectLinks>>(latest), false, ct);
            if (!Active()) return;
            if (failure is null) EndInput();
            var warning = added > 0 && !IsPersonal && paths.Any(path => !path.StartsWith(@"\\"))
                ? " Локальный путь может быть недоступен другим сотрудникам." : "";
            Message = $"Прикреплено: {added}." + (duplicates > 0 ? $" Уже в проекте: {duplicates}." : "") +
                (failure is null ? "" : " " + failure) + warning;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { if (Current(generation, ct)) Fail(new DesktopWorkResult<DesktopObjectLinks>.ServerUnavailable()); }
    }
}
