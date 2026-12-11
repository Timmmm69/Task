using Task.Desktop.Infrastructure;
using Task.Desktop.Work;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.ViewModels;

internal static class CorporateTrashCommand
{
    internal static AsyncCommand Create<T>(IDesktopWorkApiClient? client, ClosePendingOperations operations, string resource,
        Func<T, (Guid Id, long Version)> identity, Func<T, bool> canDelete, Func<bool> canRestore,
        Action<T> remove, Func<AsyncTask> refresh, string message, Action<string> feedback,
        Action<string, Func<AsyncTask>> report) where T : class
    {
        return new(async (parameter, ct) =>
        {
            var item = (T)parameter!;
            var (id, version) = identity(item);
            var result = await operations.TrackAsync(() => client!.ChangeTrashStateAsync(resource, id, version, false, ct));
            if (result is not DesktopWorkResult<bool>.Succeeded { Value: true, EntityVersion: long deletedVersion })
            {
                feedback(result switch
                {
                    DesktopWorkResult<bool>.ValidationFailure invalid => invalid.Message,
                    DesktopWorkResult<bool>.Conflict => "Запись изменилась. Обновите список перед удалением.",
                    DesktopWorkResult<bool>.Forbidden => "Недостаточно прав для удаления.",
                    _ => "Не удалось подтвердить удаление. Проверьте подключение и обновите список."
                });
                return;
            }
            await Controls.QuickDeleteButton.AnimateConfirmedRemovalAsync();
            remove(item);
            if (!canRestore()) { feedback(message); return; }
            report(message, async () =>
            {
                if (!canRestore() || await operations.TrackAsync(() => client!.ChangeTrashStateAsync(resource, id, deletedVersion, true))
                    is not DesktopWorkResult<bool>.Succeeded { Value: true })
                    throw new InvalidOperationException("Не удалось восстановить объект.");
                await refresh();
            });
        }, p => client != null && p is T row && canDelete(row));
    }
}
