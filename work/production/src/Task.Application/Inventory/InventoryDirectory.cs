using System.Globalization;
using Task.Application.ProductData;

namespace Task.Application.Inventory;

public sealed record SupplierChoice(Guid Id, string Name, CounterpartyProfile Profile);

public static class InventoryDirectory
{
    public static CounterpartyProfile FromLegacy(InventorySupplier supplier) => new()
    {
        Phones = supplier.Phone,
        TaxId = supplier.TaxDetails,
        ContactPerson = supplier.Contact
    };

    // Only the view contains the full directory. Persisted supplier rows are
    // historical keys and snapshots, never a cache of the actor's address book.
    public static StoredInventory Project(StoredInventory stored, IReadOnlyList<SupplierChoice> available)
    {
        var byId = available.ToDictionary(x => x.Id);
        var used = new HashSet<Guid>();
        var keys = stored.Data.Suppliers.Select(x => x.Id).ToHashSet();
        var result = new List<InventorySupplier>();
        foreach (var old in stored.Data.Suppliers)
        {
            if (old.ContactId is { } id && byId.TryGetValue(id, out var party))
            {
                used.Add(id);
                result.Add(Current(old.Id, party));
            }
            else if (stored.Data.Movements.Any(m => m.SupplierId == old.Id || m.Lines.Any(l => l.SupplierId == old.Id)))
                result.Add(new(old.Id, old.Name, Unavailable: true));
        }
        foreach (var party in available.Where(x => !used.Contains(x.Id)))
        {
            var key = party.Id.ToString("D");
            while (!keys.Add(key)) key = "_" + key;
            result.Add(Current(key, party));
        }
        return stored with
        {
            BackupSuppliers = stored.Data.Suppliers,
            Data = stored.Data with
            {
                Suppliers = result.OrderBy(x => x.Name, StringComparer.Create(CultureInfo.GetCultureInfo("ru-RU"), true))
                    .ThenBy(x => x.Id).ToArray()
            }
        };

        static InventorySupplier Current(string key, SupplierChoice party) =>
            new(key, party.Name, ContactId: party.Id, Activity: party.Profile.Activity);
    }

    public static StoredInventory Apply(StoredInventory stored, InventoryCommand command,
        IReadOnlyList<SupplierChoice> available, DateOnly today, long timestamp)
    {
        if (command.Revision != stored.Revision) throw new InventoryConflictException();
        if (command is { Action: "move", Movement: { } movement })
        {
            var choices = Project(stored, available).Data.Suppliers.ToDictionary(x => x.Id);
            var snapshots = stored.Data.Suppliers.ToDictionary(x => x.Id);
            var selected = movement.Type == "receipt" ? new[] { movement.SupplierId } :
                movement.Lines?.Select(x => x?.SupplierId) ?? [];
            foreach (var id in selected.OfType<string>().Where(x => x.Length > 0))
            {
                if (!choices.TryGetValue(id, out var choice) || choice.Unavailable)
                    throw new InventoryValidationException("Поставщик недоступен. Обновите список и выберите контрагента.");
                snapshots.TryAdd(id, choice with { Activity = null });
            }
            stored = stored with { Data = stored.Data with { Suppliers = snapshots.Values.ToArray() } };
        }
        if (command is { Action: "supplier", Supplier: { } supplier } &&
            (supplier.ContactId is not null || stored.Data.Suppliers.Any(x => x.Id == supplier.Id)))
            throw new InventoryValidationException("Измените поставщика в карточке контрагента.");
        var next = InventoryAccounting.Apply(stored, command, today, timestamp);
        if (command.Action is not ("import" or "demo")) return next;
        var allowed = available.Select(x => x.Id).ToHashSet();
        var old = stored.Data.Suppliers.ToDictionary(x => x.Id);
        return next with { Data = next.Data with { Suppliers = next.Data.Suppliers.Select(Restore).ToArray() } };

        InventorySupplier Restore(InventorySupplier s)
        {
            if (old.TryGetValue(s.Id, out var previous) && (s.ContactId is null || previous.ContactId == s.ContactId))
                return previous;
            if (s.ContactId is { } id && !allowed.Contains(id))
                throw new InventoryValidationException("В копии есть недоступный контрагент. Проверьте рабочее пространство.");
            return s with { Unavailable = false, Activity = null };
        }
    }
}
