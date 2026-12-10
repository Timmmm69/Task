using Task.Application;
using Task.Domain;

namespace Task.Tests;

public sealed partial class PostgresProductApiTests
{
    [RequiresPostgresFact]
    public async global::System.Threading.Tasks.Task TrashedTask_IsRestorableOnlyThroughActorScopedVisibility()
    {
        using var db = Database.Create()!;
        db.Sql("INSERT INTO iam.user_roles(user_account_id,role_id) VALUES($1,$2);", db.User, db.Role("system_employee"));
        db.Sql("INSERT INTO iam.user_roles(user_account_id,role_id) VALUES($1,$2);", db.OtherUser, db.Role("system_employee"));
        var created = TaskAggregate.Create(Guid.NewGuid(), db.Organization, db.User, "Private cancelled", DateTimeOffset.UtcNow)
            .Cancel(db.User, DateTimeOffset.UtcNow.AddMinutes(1));
        var lifecycle = new TaskLifecycleService(db.Runtime.CreateTaskStore());
        lifecycle.Create(created.Metadata.Id, db.Organization, db.User, created.Title, created.Metadata.CreatedAtUtc);
        var stored = db.Runtime.CreateTaskStore().Get(created.Metadata.Id, db.Organization)!;
        lifecycle.Cancel(db.Organization, stored.Metadata.Id, stored.Metadata.Version, db.User, DateTimeOffset.UtcNow.AddMinutes(1));
        stored = db.Runtime.CreateTaskStore().Get(created.Metadata.Id, db.Organization)!;
        lifecycle.MoveToTrash(db.Organization, stored.Metadata.Id, stored.Metadata.Version, db.User, DateTimeOffset.UtcNow.AddMinutes(2));

        var reads = db.Runtime.CreateTaskReadStore();
        Assert.Null(await reads.GetVisibleByIdAsync(db.Organization, created.Metadata.Id, db.User));
        Assert.NotNull(await reads.GetVisibleIncludingTrashedByIdAsync(db.Organization, created.Metadata.Id, db.User));
        Assert.Null(await reads.GetVisibleIncludingTrashedByIdAsync(db.Organization, created.Metadata.Id, db.OtherUser));
        Assert.NotNull(await reads.GetWritableIncludingTrashedByIdAsync(db.Organization, created.Metadata.Id, db.User));
        db.Sql("UPDATE work.tasks SET card_content = card_content || jsonb_build_object('watcherIds',jsonb_build_array($1::uuid::text)) WHERE id=$2;",
            db.OtherUser, created.Metadata.Id);
        Assert.NotNull(await reads.GetVisibleIncludingTrashedByIdAsync(db.Organization, created.Metadata.Id, db.OtherUser));
        Assert.Null(await reads.GetWritableIncludingTrashedByIdAsync(db.Organization, created.Metadata.Id, db.OtherUser));
    }
}
