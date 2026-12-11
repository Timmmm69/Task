using Microsoft.Data.Sqlite;
using System.Text.Json;
using Task.Application.Inventory;
using Task.Desktop.Inventory;
using Async = System.Threading.Tasks;

namespace Task.Desktop.Personal;

internal sealed class PersonalInventoryClient(PersonalTaskStore store, TimeProvider clock) : IDesktopInventoryClient
{
    public bool IsCorporate => false;

    public Async.Task<InventorySnapshot> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Async.Task.FromResult(store.ReadInventory().Project(store.LocalActorId, administrator: true));
    }

    public Async.Task<InventorySnapshot> ApplyAsync(InventoryCommand command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var now = clock.GetLocalNow();
        var next = store.ApplyInventory(command, DateOnly.FromDateTime(now.DateTime), now.ToUnixTimeMilliseconds());
        return Async.Task.FromResult(next.Project(store.LocalActorId, administrator: true));
    }

    public Async.Task<InventoryManager[]> ManagersAsync(CancellationToken token) => Async.Task.FromResult(Array.Empty<InventoryManager>());
}

public sealed partial class PersonalTaskStore
{
    private const string InventoryMetadataKey = "MaterialInventory";

    private static StoredInventory Stored(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT value FROM personal_metadata WHERE key=$key;";
        read.Parameters.AddWithValue("$key", InventoryMetadataKey);
        return read.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize<StoredInventory>(json, InventoryJson.Options)
                ?? throw new InventoryValidationException("Личные данные склада повреждены.")
            : new(0, InventoryData.Empty(), null);
    }

    internal static void MigrateSuppliers(SqliteConnection connection, SqliteTransaction transaction)
    {
        var stored = Stored(connection, transaction);
        if (stored.Data.Suppliers.Any(s => s.ContactId is null)) Persist(connection, transaction, stored);
    }

    private static StoredInventory Persist(SqliteConnection connection, SqliteTransaction transaction, StoredInventory stored)
    {
        for (var i = 0; i < stored.Data.Suppliers.Length; i++)
        {
            var supplier = stored.Data.Suppliers[i];
            if (supplier.ContactId is not null) continue;
            var id = Guid.NewGuid();
            using var create = connection.CreateCommand();
            create.Transaction = transaction;
            create.CommandText = """
                INSERT INTO personal_contacts(id,version,first_name,display_name,notes,profile,updated_at)
                VALUES($id,1,$first,$name,$note,$profile,$now)
                """;
            create.Parameters.AddWithValue("$id", id.ToString("D"));
            create.Parameters.AddWithValue("$first", Task.Application.ProductData.CounterpartyProfile.ShortName(supplier.Name));
            create.Parameters.AddWithValue("$name", supplier.Name);
            create.Parameters.AddWithValue("$note", (object?)supplier.Note ?? DBNull.Value);
            create.Parameters.AddWithValue("$profile", InventoryDirectory.FromLegacy(supplier).Serialize());
            create.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            create.ExecuteNonQuery();
            stored.Data.Suppliers[i] = supplier with { ContactId = id };
        }
        using var write = connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText = """
            INSERT INTO personal_metadata(key,value) VALUES($key,$value)
            ON CONFLICT(key) DO UPDATE SET value=excluded.value;
            """;
        write.Parameters.AddWithValue("$key", InventoryMetadataKey);
        write.Parameters.AddWithValue("$value", JsonSerializer.Serialize(stored, InventoryJson.Options));
        write.ExecuteNonQuery();
        return stored;
    }

    private SupplierChoice[] DirectoryChoices() => Contacts().Select(c => new SupplierChoice(c.Id, c.DisplayName, c.Profile)).ToArray();

    internal StoredInventory ReadInventory() => Locked(() =>
        InventoryDirectory.Project(Stored(_database.Connection, null), DirectoryChoices()));

    internal StoredInventory ApplyInventory(InventoryCommand command, DateOnly today, long timestamp) => Locked(() =>
    {
        var choices = DirectoryChoices();
        using var tx = _database.Connection.BeginTransaction();
        var next = InventoryDirectory.Apply(Stored(_database.Connection, tx), command, choices, today, timestamp);
        Persist(_database.Connection, tx, next);
        tx.Commit();
        return InventoryDirectory.Project(next, DirectoryChoices());
    });
}
