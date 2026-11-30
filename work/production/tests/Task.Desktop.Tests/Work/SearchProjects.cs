using Task.Desktop.Projects;
namespace Task.Desktop.Tests.Work;

internal sealed class SearchProjects : IDesktopProjectsApiClient
{
    public static readonly Guid Id = Guid.NewGuid();
    public int Calls { get; private set; }
    public DesktopProjectResult<DesktopProjectPage> Projects { get; set; } = new DesktopProjectResult<DesktopProjectPage>.Succeeded(
        new([new(Id, Guid.NewGuid(), 1, "Проект Альфа", null, Guid.NewGuid(), null, DesktopProjectStatus.Active,
            null, null, null, null, null, "active")], null, false));
    public Func<string?, CancellationToken, System.Threading.Tasks.Task<DesktopProjectResult<DesktopProjectPage>>>? Handler { get; set; }
    public System.Threading.Tasks.Task<DesktopProjectResult<DesktopProjectPage>> GetProjectsAsync(string? cursor = null, CancellationToken cancellationToken = default, string? query = null)
    {
        Calls++;
        return Handler?.Invoke(cursor, cancellationToken) ?? System.Threading.Tasks.Task.FromResult(Projects);
    }
    public System.Threading.Tasks.Task<DesktopProjectResult<IReadOnlyList<DesktopProjectRoleDto>>> GetRolesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<DesktopProjectResult<IReadOnlyList<DesktopProjectMemberDto>>> GetMembersAsync(Guid projectId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<DesktopProjectResult<DesktopProjectDto>> CreateProjectAsync(DesktopProjectDraft draft, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<DesktopProjectResult<DesktopProjectDto>> UpdateProjectAsync(Guid id, long version, DesktopProjectDraft draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<DesktopProjectResult<DesktopProjectMemberDto>> AddMemberAsync(Guid projectId, long projectVersion, Guid userId, Guid roleId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<DesktopProjectResult<DesktopProjectDto>> GetProjectAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<DesktopProjectResult<DesktopProjectDto>> ArchiveProjectAsync(Guid id, long version, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<DesktopProjectResult<DesktopProjectMemberDto>> ChangeMemberRoleAsync(Guid projectId, long projectVersion, Guid userId, Guid roleId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public System.Threading.Tasks.Task<DesktopProjectResult<DesktopProjectDto>> RemoveMemberAsync(Guid projectId, long projectVersion, Guid userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
