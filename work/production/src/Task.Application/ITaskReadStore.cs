namespace Task.Application;

/// <summary>
/// Asynchronous read-only port for the active task projection. This is kept
/// separate from <see cref="ITaskAggregateStore"/> so list queries never load
/// aggregates one at a time.
/// </summary>
public interface ITaskReadStore
{
    global::System.Threading.Tasks.Task<TaskReadProjection?> GetByIdAsync(
        Guid organizationId,
        Guid taskId,
        CancellationToken cancellationToken = default);

    global::System.Threading.Tasks.Task<TaskReadProjection?> GetVisibleByIdAsync(
        Guid organizationId, Guid taskId, Guid actorUserId, CancellationToken cancellationToken = default) =>
        GetByIdAsync(organizationId, taskId, cancellationToken);

    /// <summary>
    /// Reads an actor-visible task while it is in the reversible trash state.
    /// Restore uses this authorization boundary before loading the aggregate.
    /// </summary>
    global::System.Threading.Tasks.Task<TaskReadProjection?> GetVisibleIncludingTrashedByIdAsync(
        Guid organizationId, Guid taskId, Guid actorUserId, CancellationToken cancellationToken = default) =>
        GetVisibleByIdAsync(organizationId, taskId, actorUserId, cancellationToken);

    /// <summary>
    /// Reads a task only when the actor can apply <c>Task.Update</c> to this
    /// object. Lifecycle transitions must use this boundary rather than the
    /// read-visibility query: being able to see an assigned task does not
    /// grant permission to delete it.
    /// </summary>
    global::System.Threading.Tasks.Task<TaskReadProjection?> GetWritableIncludingTrashedByIdAsync(
        Guid organizationId, Guid taskId, Guid actorUserId, CancellationToken cancellationToken = default);

    global::System.Threading.Tasks.Task<TaskReadPage> GetPageAsync(
        TaskReadPageRequest request,
        CancellationToken cancellationToken = default);
}
