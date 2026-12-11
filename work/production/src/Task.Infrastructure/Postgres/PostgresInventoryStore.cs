using Npgsql;
using NpgsqlTypes;
using System.Text.Json;
using Task.Application.Inventory;
using Task.Application.ProductData;
using Task.Infrastructure.Persistence;

namespace Task.Infrastructure.Postgres;

internal sealed class PostgresInventoryStore(NpgsqlDataSource source) : IInventoryStore, IInventoryDirectoryStore
{
    public async System.Threading.Tasks.Task<StoredInventory> ReadAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var command = source.CreateCommand("""
            SELECT revision, document, manager_id FROM work.material_inventory WHERE organization_id = @org
            """);
        command.Parameters.AddWithValue("org", organizationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(reader.GetInt64(0), InventoryJson.Read(reader.GetString(1)), reader.IsDBNull(2) ? null : reader.GetGuid(2))
            : new(0, InventoryData.Empty(), null);
    }

    public async System.Threading.Tasks.Task<bool> TrySaveAsync(Guid organizationId, StoredInventory next, CancellationToken cancellationToken)
    {
        await using var connection = await source.OpenConnectionAsync(cancellationToken);
        return await SaveAsync(connection, organizationId, next, cancellationToken);
    }

    private static async System.Threading.Tasks.Task<bool> SaveAsync(NpgsqlConnection connection, Guid organizationId,
        StoredInventory next, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(next.Revision == 1
            ? """
                INSERT INTO work.material_inventory (organization_id, revision, document, manager_id)
                VALUES (@org, @revision, @document, @manager) ON CONFLICT (organization_id) DO NOTHING
                """
            : """
                UPDATE work.material_inventory SET revision = @revision, document = @document, manager_id = @manager
                WHERE organization_id = @org AND revision = @revision - 1
                """, connection);
        command.Parameters.AddWithValue("org", organizationId);
        command.Parameters.AddWithValue("revision", next.Revision);
        command.Parameters.AddWithValue("document", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(next.Data, InventoryJson.Options));
        command.Parameters.AddWithValue("manager", NpgsqlDbType.Uuid, (object?)next.ManagerId ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async System.Threading.Tasks.Task<StoredInventory> WithDirectoryAsync(InventoryActor actor, StoredInventory current, CancellationToken token)
    {
        if (!actor.Administrator && current.ManagerId != actor.User) return current;
        await using var connection = await source.OpenConnectionAsync(token);
        return InventoryDirectory.Project(current, await DirectoryAsync(connection, actor, false, token));
    }

    private static async System.Threading.Tasks.Task<List<SupplierChoice>> DirectoryAsync(NpgsqlConnection connection,
        InventoryActor actor, bool writing, CancellationToken token)
    {
        if (!actor.ReadContacts) return [];
        await using var command = new NpgsqlCommand("""
            SELECT p.id,p.display_name,p.activity FROM (
                SELECT id,organization_id,display_name,profile->>'activity' AS activity FROM crm.contacts
                UNION ALL SELECT id,organization_id,name,industry FROM crm.companies
            ) p JOIN core.objects o ON o.organization_id=p.organization_id AND o.id=p.id
            WHERE p.organization_id=@org AND o.lifecycle_state='active'
              AND iam.object_allowed(@org,o.id,@actor,'contact.read',@admin)
            """ + (writing ? " ORDER BY o.id FOR SHARE OF o" : ""), connection);
        command.Parameters.AddWithValue("org", actor.Organization);
        command.Parameters.AddWithValue("actor", actor.User);
        command.Parameters.AddWithValue("admin", actor.Administrator);
        var parties = new List<SupplierChoice>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            parties.Add(new(reader.GetGuid(0), reader.GetString(1), new() { Activity = reader.IsDBNull(2) ? null : reader.GetString(2) }));
        return parties;
    }

    public async System.Threading.Tasks.Task<StoredInventory> ApplyAsync(InventoryActor actor, StoredInventory current,
        InventoryCommand command, DateOnly today, long timestamp, CancellationToken token)
    {
        await using var connection = await source.OpenConnectionAsync(token);
        await using var tx = await connection.BeginTransactionAsync(token);
        var parties = await DirectoryAsync(connection, actor, command.Action is "move" or "import", token);
        var next = InventoryDirectory.Apply(current, command, parties, today, timestamp);
        var api = new PostgresProductApiStore(source);
        for (var i = 0; i < next.Data.Suppliers.Length; i++)
        {
            var supplier = next.Data.Suppliers[i];
            if (supplier.ContactId is not null) continue;
            if (!actor.ReadContacts || !actor.CreateContacts)
                throw new ProductApiException(403, "FORBIDDEN", "Нет прав на создание контрагента.");
            var id = api.CreateSupplier(connection, tx, actor, supplier);
            next.Data.Suppliers[i] = supplier with { ContactId = id };
            parties.Add(new(id, supplier.Name, InventoryDirectory.FromLegacy(supplier)));
        }
        if (!await SaveAsync(connection, actor.Organization, next, token)) throw new InventoryConflictException();
        await tx.CommitAsync(token);
        return InventoryDirectory.Project(next, parties);
    }
}
