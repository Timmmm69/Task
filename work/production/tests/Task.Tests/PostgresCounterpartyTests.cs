using System.Text.Json;
using System.Text.Json.Nodes;
using Task.Application.Inventory;
using Task.Application.ProductData;
using Async = System.Threading.Tasks;

namespace Task.Tests;

public sealed partial class PostgresProductApiTests
{
    [RequiresPostgresFact]
    public void CounterpartyTaskLinkPreventsDeletionUntilDetached()
    {
        using var db = Database.Create()!;
        var party = Id(db.Call("contacts", "create", """{"displayName":"Компания"}"""));
        var task = Task.Domain.TaskAggregate.Create(Guid.NewGuid(), db.Organization, db.User, "Заявка", DateTimeOffset.UtcNow);
        db.Runtime.CreateTaskStore().Add(task);
        var id = task.Metadata.Id;
        var link = db.Call("objects", "link-add", new JsonObject
        {
            ["sourceObjectId"] = id,
            ["targetObjectId"] = party,
            ["linkType"] = "task_contact"
        }.ToJsonString(), id, 1);
        Assert.Equal("COUNTERPARTY_IN_USE", Assert.Throws<ProductApiException>(() =>
            db.Call("contacts", "trash", id: party, version: 1)).Code);
        db.Call("objects", "link-remove", id: id, version: 2, child: Id(link));
        db.Call("contacts", "trash", id: party, version: 1);

        var primary = Id(db.Call("contacts", "create", """{"displayName":"Подрядчик"}"""));
        var card = new Task.Domain.TaskCardContent { PrimaryCounterpartyObjectId = primary };
        db.Runtime.CreateTaskStore().Add(Task.Domain.TaskAggregate.Create(Guid.NewGuid(), db.Organization,
            db.User, "Договор", DateTimeOffset.UtcNow, content: card));
        Assert.Equal("COUNTERPARTY_IN_USE", Assert.Throws<ProductApiException>(() =>
            db.Call("contacts", "trash", id: primary, version: 1)).Code);
    }

    [RequiresPostgresFact]
    public async Async.Task CounterpartyMigrationKeepsExplicitSupplierLotsAcrossRestoreAndRename()
    {
        var date = new DateOnly(2026, 12, 1);
        var legacy = InventoryData.Empty() with
        {
            Materials = [new("m", "Маски", "шт.", 0)],
            Suppliers = [new("A", "Поставщик А", TaxDetails: "001"), new("B", "Поставщик Б", "12-34", "Иван", "001", "Склад")],
            Movements = [
                new("lot-A", "receipt", date, 1, [new("a", "m", 3, 10)], "A", "01"),
                new("lot-B", "receipt", date.AddDays(1), 2, [new("b", "m", 3, 30)], "B", "02"),
                new("issue", "issue", date.AddDays(2), 3, [new("i", "m", 2, SupplierId: "B")])]
        };
        var v1 = JsonSerializer.Serialize(legacy, InventoryJson.Options);
        Assert.DoesNotContain("contactId", v1);
        Check(InventoryJson.Read(v1));
        using var db = Database.Create(24)!;
        var store = db.ApiRuntime.CreateInventoryStore();
        Assert.True(await store.TrySaveAsync(db.Organization, new(1, legacy, db.User), default));
        Check((await store.ReadAsync(db.Organization, default)).Data);
        var migrator = db.Runtime.CreateMigrator();
        await migrator.ApplyPendingAsync();
        var first = await store.ReadAsync(db.Organization, default);
        Check(first.Data);
        var party = first.Data.Suppliers.Single(s => s.Id == "B").ContactId!.Value;
        Assert.NotEqual(party, first.Data.Suppliers.Single(s => s.Id == "A").ContactId);
        await migrator.ApplyPendingAsync();
        var second = await store.ReadAsync(db.Organization, default);
        Check(second.Data);
        Assert.Equal(party, second.Data.Suppliers.Single(s => s.Id == "B").ContactId);
        Assert.Equal(2, db.Count("crm.contacts"));
        var directory = Assert.IsAssignableFrom<IInventoryDirectoryStore>(store);
        var actor = new InventoryActor(db.Organization, db.User, true, true, true);
        var restored = await directory.ApplyAsync(actor, second, new(1, "import", Backup: InventoryJson.Read(v1)), date, 4, default);
        Check(restored.Data);
        Assert.Equal(2, db.Count("crm.contacts"));
        var card = db.Call("contacts", "get", id: party).Body!;
        Assert.Equal("12-34", card["profile"]!["phones"]!.ToString());
        Assert.Equal("Иван", card["profile"]!["contactPerson"]!.ToString());
        Assert.Equal("Склад", card["notes"]!.ToString());
        db.Call("contacts", "patch", """{"displayName":"Поставщик А"}""", party, 1);
        var raw = await store.ReadAsync(db.Organization, default);
        Check(raw.Data);
        Assert.Equal("Поставщик Б", raw.Data.Suppliers.Single(s => s.Id == "B").Name);
        var live = await directory.WithDirectoryAsync(actor, raw, default);
        Assert.All(live.Data.Suppliers, s => Assert.Equal("Поставщик А", s.Name));
        Check(live.Data);
        Assert.Equal(409, Assert.Throws<ProductApiException>(() => db.Call("contacts", "trash", "{}", party, 2)).Status);
        var added = await directory.ApplyAsync(actor, raw, new(2, "supplier", Supplier: new("C", "Новый")), date, 5, default);
        var id = added.Data.Suppliers.Single(s => s.Id == "C").ContactId!.Value;
        Assert.Equal("Новый", db.Call("contacts", "get", id: id).Body!["displayName"]!.ToString());
        Assert.Equal(3, db.Count("crm.contacts"));
        Assert.Equal(2, db.Count("governance.outbox_messages"));
        Assert.Equal("Поставщик Б", restored.BackupSuppliers!.Single(x => x.Id == "B").Name);
        var move = new InventoryMovement("new-receipt", "receipt", date.AddDays(3), 6, [new("new", "m", 1, 5)], "C");
        var command = new InventoryCommand(3, "move", Movement: move);
        var latest = await store.ReadAsync(db.Organization, default);
        await Assert.ThrowsAsync<InventoryValidationException>(() => directory.ApplyAsync(actor with { ReadContacts = false },
            latest, command, date, 6, default));
        var next = await directory.ApplyAsync(actor, latest, command, date, 6, default);
        Assert.Equal(3, next.Data.Suppliers.Length);
        Assert.Equal(3, db.Count("crm.contacts"));
        Assert.Equal("lot-B", Assert.Single(InventoryAccounting.Calculate(next.Data).Allocations["issue"]).ReceiptId);

        static void Check(InventoryData data)
        {
            var ledger = InventoryAccounting.Calculate(data);
            var line = Assert.Single(ledger.Allocations["issue"]);
            Assert.Equal("B", line.SupplierId);
            Assert.Equal("lot-B", line.ReceiptId);
            Assert.Equal(60m, ledger.MovementTotals["issue"]);
            var stock = Assert.Single(ledger.Stock);
            Assert.Equal(4m, stock.Quantity);
            Assert.Equal(60m, stock.Value);
        }
    }

    [RequiresPostgresFact]
    public void CounterpartyDirectoryPagesContactsAndCompaniesTogether()
    {
        using var db = Database.Create()!;
        var last = Id(db.Call("contacts", "create", """{"displayName":"Янтарь"}"""));
        var first = Id(db.Call("companies", "create", """{"name":"Альфа","industry":"Услуги"}"""));
        var middle = Id(db.Call("contacts", "create", """{"displayName":"Бета"}"""));
        var page = db.Call("contacts", "list", query: new() { ["directory"] = "true", ["limit"] = "2" }).Body!;
        var items = page["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Equal(first.ToString(), items[0]!["id"]!.ToString());
        Assert.Equal("company", items[0]!["objectType"]!.ToString());
        Assert.Equal(middle.ToString(), items[1]!["id"]!.ToString());
        var cursor = page["nextCursor"]!.ToString();
        var next = db.Call("contacts", "list", query: new() { ["directory"] = "true", ["limit"] = "2", ["cursor"] = cursor }).Body!;
        Assert.Equal(last.ToString(), Assert.Single(next["items"]!.AsArray())!["id"]!.ToString());
        Assert.Null(next["nextCursor"]);
        var match = db.Call("contacts", "list", query: new() { ["directory"] = "true", ["q"] = "Услуги" }).Body!;
        Assert.Equal(first.ToString(), Assert.Single(match["items"]!.AsArray())!["id"]!.ToString());
        var hidden = db.Call("contacts", "list", user: db.OtherUser, admin: false, query: new() { ["directory"] = "true" }).Body!;
        Assert.Empty(hidden["items"]!.AsArray());
    }

    [RequiresPostgresFact]
    public void CounterpartyProfileUsesParentVersionAndVisibility()
    {
        using var db = Database.Create()!;
        var id = Id(db.Call("contacts", "create", """{"displayName":"А1"}"""));
        var profile = new CounterpartyProfile
        {
            FullName = "Полное имя",
            Activity = "Связь",
            TaxId = "0001",
            Phones = "12-34, +375 29 555 44 33",
            Agreements = [new(Guid.NewGuid(), "01/а", Term: AgreementTerm.Indefinite), new(Guid.NewGuid(), "02")]
        };
        var body = new JsonObject { ["profile"] = JsonNode.Parse(profile.Serialize()) }.ToJsonString();
        db.Call("contacts", "patch", body, id, 1);
        var read = db.Call("contacts", "get", id: id).Body!;
        Assert.Equal(profile.Agreements, CounterpartyProfile.Parse(read["profile"]!.ToJsonString()).Agreements);
        foreach (var q in new[] { "Полное", "Связь", "0001", "5554433" })
            Assert.Single(db.Call("contacts", "list", query: new() { ["q"] = q }).Body!["items"]!.AsArray());
        Assert.Throws<ProductApiException>(() => db.Call("contacts", "patch", body, id, 1));
        Assert.Throws<ProductApiException>(() => db.Call("contacts", "get", id: id, user: db.OtherUser, admin: false));
        Assert.Equal(409, Assert.Throws<ProductApiException>(() => db.Call("contacts", "trash", "{}", id, 2)).Status);
        db.Call("contacts", "patch", """{"profile":{"agreements":[]}}""", id, 2);
        db.Call("contacts", "trash", "{}", id, 3);
        Assert.Equal(4, db.Count("governance.outbox_messages"));
    }
}
