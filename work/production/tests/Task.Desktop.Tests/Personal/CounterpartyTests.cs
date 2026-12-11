using System.IO;
using System.Text.Json;
using Task.Application.Inventory;
using Task.Application.ProductData;
using Task.Desktop.Personal;
using Task.Desktop.TaskApi;
using Task.Desktop.ViewModels;
using Task.Desktop.Work;

namespace Task.Desktop.Tests.Personal;

public sealed class CounterpartyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Task-party-tests", Guid.NewGuid().ToString("N"));
    private PersonalDataPaths Paths => new(_root);
    private static readonly DateOnly Today = new(2026, 12, 12);

    [Fact]
    public async System.Threading.Tasks.Task NameOnlyCreateEditSearchAndRestartPreserveAgreementIdentity()
    {
        var full = new CounterpartyProfile
        {
            Kind = CounterpartyKind.Organization,
            FullName = "Открытое общество",
            Activity = "Связь",
            TaxId = "00042",
            City = "Минск",
            Address = "ул. Мира",
            License = "AB/1",
            Phones = "12-34, +375 (29) 555-44-33",
            Payment = PaymentMethod.Mixed,
            Agreements = [new(Guid.NewGuid(), "A/1-01", Today, null, AgreementTerm.Indefinite, null, Renewal.NotProvided,
                "Интернет", "Мария", "1234"), new(Guid.NewGuid(), "Б", Today, Today.AddYears(1), AgreementTerm.Fixed, "1 год")]
        };
        Guid id;
        using (var store = new PersonalTaskStore(Paths))
        {
            using var vm = new PersonalWorkspaceViewModel(store);
            vm.Area = vm.Areas.Single(x => x.Area == WorkHubArea.Contacts);
            vm.Hub.NewContactDisplayName = "А1";
            Assert.True(await vm.Hub.CreateContactCommand.ExecuteAsync());
            var created = Assert.Single(vm.VisibleContacts).Source;
            id = created.Id;
            var draft = new CounterpartyDraft(full);
            var updated = store.SaveParty(created with { Profile = draft.Build() });
            Assert.Throws<PersonalVersionConflictException>(() => store.SaveParty(created));
            Assert.Throws<ArgumentException>(() => store.ChangeWorkspaceLifecycle(id, updated.Version, "trash"));
            foreach (var name in new[] { "beta", "Янтарь", "Белпочта", "Alpha" }) store.CreateContact(name, null, name);
            await vm.Hub.RefreshCommand.ExecuteAsync();
            Assert.Equal(["А1", "Белпочта", "Янтарь", "Alpha", "beta"], vm.VisibleContacts.Select(x => x.Name));
            foreach (var query in new[] { "а1", "ОТКРЫТОЕ", "связь", "00042", "12-34", "5554433" })
            {
                vm.ContactQuery = query;
                Assert.Equal(id, Assert.Single(vm.VisibleContacts).Id);
            }
            Assert.Equal(id, Assert.Single(store.SearchPersonal("Связь")).ObjectId);
        }
        using var reopened = new PersonalTaskStore(Paths);
        var row = reopened.Contacts().Single(c => c.Id == id);
        Assert.Equal(full.Serialize(), row.Profile.Serialize());
        var edit = new CounterpartyDraft(row.Profile);
        edit.Agreements.RemoveAt(0);
        edit.Agreements[0].Number = "В/3";
        var saved = reopened.SaveParty(row with { Profile = edit.Build() });
        Assert.Equal(full.Agreements[1].Id, Assert.Single(saved.Profile.Agreements).Id);
        Assert.Equal("В/3", saved.Profile.Agreements[0].Number);
    }

    [Fact]
    public void PrimaryTaskLinkIsValidatedAndDetachesIndependently()
    {
        using var store = new PersonalTaskStore(Paths);
        var row = store.CreateContact("Person", null, "Person");
        Assert.Throws<ArgumentException>(() => store.Create(new("Чужая запись", DesktopTaskPriority.Normal,
            card: new() { PrimaryCounterpartyObjectId = Guid.NewGuid() })));
        var task = store.Create(new("Позвонить", DesktopTaskPriority.Normal, card: new() { PrimaryCounterpartyObjectId = row.Id }));
        Assert.Equal(row.Id, store.Get(task.Id)!.Card!.PrimaryCounterpartyObjectId);
        Assert.Throws<ArgumentException>(() => store.ChangeWorkspaceLifecycle(row.Id, row.Version, "trash"));
        var saved = store.Patch(new(task.Id, task.Version, cardPatch: """{"primaryCounterpartyObjectId":null}"""));
        Assert.Null(saved.Card!.PrimaryCounterpartyObjectId);
        Assert.Equal(row.Id, Assert.Single(store.Contacts()).Id);
        store.ChangeWorkspaceLifecycle(row.Id, row.Version, "trash");
        Assert.Empty(store.Contacts());
    }

    [Fact]
    public void UpgradeV8KeepsOldTaskAndSupplierKeysAndReusesLiveDirectory()
    {
        var legacyId = Guid.NewGuid();
        var legacy = InventoryData.Empty() with
        {
            Materials = [new("m", "Маски", "шт.", 0)],
            Suppliers = [new("old", "А1", "12-34", "Олег", "0012", "Заметка")],
            Movements = [new("r", "receipt", Today, 1, [new("l", "m", 2, 10)], "old", "001")]
        };
        using (var db = new PersonalDatabase(Paths, targetVersion: 8))
        {
            using var command = db.Connection.CreateCommand();
            command.CommandText = """
                INSERT INTO personal_metadata VALUES('MaterialInventory',$json);
                INSERT INTO personal_contacts VALUES($id,1,'Иван','Иванов','А1','Прежний','active','2026-12-01T12:00:00Z');
                INSERT INTO tasks(id,version,created_at,updated_at,title,status,priority,counterparty_id)
                VALUES($task,1,'2026-12-01T12:00:00Z','2026-12-01T12:00:00Z','Задача',0,0,$id);
                """;
            command.Parameters.AddWithValue("$task", Guid.NewGuid().ToString("D"));
            command.Parameters.AddWithValue("$id", legacyId.ToString("D"));
            command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(new StoredInventory(7, legacy), InventoryJson.Options));
            command.ExecuteNonQuery();
        }
        Guid migrated;
        using (var store = new PersonalTaskStore(Paths))
        {
            Assert.Equal(2, store.Contacts().Count);
            var party = store.Contacts().Single(c => c.Id != legacyId);
            migrated = party.Id;
            Assert.Equal("Олег", party.Profile.ContactPerson);
            Assert.Equal("12-34", party.Profile.Phones);
            Assert.Equal("0012", party.Profile.TaxId);
            Assert.Equal("Заметка", party.Notes);
            Assert.Equal(legacyId, Assert.Single(store.List()).Card!.PrimaryCounterpartyObjectId);
            var renamed = store.SaveParty(party with { DisplayName = "Новый А1" });
            Assert.Throws<ArgumentException>(() => store.ChangeWorkspaceLifecycle(migrated, renamed.Version, "trash"));
            var restored = store.ApplyInventory(new(7, "import", Backup: legacy), Today, 2);
            Assert.Equal("Новый А1", restored.Data.Suppliers.Single(s => s.Id == "old").Name);
            var backupSupplier = Assert.Single(restored.BackupSuppliers!);
            Assert.Equal("12-34", backupSupplier.Phone);
            Assert.Equal("А1", backupSupplier.Name);
            Assert.Equal("old", Assert.Single(restored.Data.Movements).SupplierId);
            var move = new InventoryMovement("again", "receipt", Today, 3, [new("x", "m", 1, 5)], legacyId.ToString("D"));
            store.ApplyInventory(new(8, "move", Movement: move), Today, 3);
            store.ApplyInventory(new(9, "supplier", Supplier: new("new", "Поставщик")), Today, 4);
        }
        using var reopened = new PersonalTaskStore(Paths);
        Assert.Equal(3, reopened.Contacts().Count);
        Assert.Contains(reopened.Contacts(), x => x.DisplayName == "Поставщик");
        var inventory = reopened.ReadInventory();
        Assert.Equal(migrated, inventory.Data.Suppliers.Single(s => s.Id == "old").ContactId);
        Assert.Equal(25m, Assert.Single(InventoryAccounting.Calculate(inventory.Data).Stock).Value);
    }

    [Fact]
    public void InvalidTermsAndDuplicateChildIdentifiersAreRejected()
    {
        var contract = new CounterpartyAgreement(Guid.NewGuid(), Signed: Today);
        Assert.Throws<ArgumentException>(() => new CounterpartyProfile { Agreements = [contract, contract] }.Validate());
        Assert.Throws<ArgumentException>(() => new CounterpartyProfile { Agreements = [contract with { Expires = Today.AddDays(-1) }] }.Validate());
        Assert.Throws<ArgumentException>(() => new CounterpartyProfile { Agreements = [contract with { Term = (AgreementTerm)100 }] }.Validate());
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
