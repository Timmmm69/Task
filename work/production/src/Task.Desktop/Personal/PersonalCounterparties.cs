using Microsoft.Data.Sqlite;
using Task.Application.ProductData;
using Task.Desktop.Work;

namespace Task.Desktop.Personal;

public sealed partial class PersonalTaskStore
{
    private void CheckContactUsage(Guid id, SqliteTransaction tx, bool permanent = false)
    {
        using var check = Command("""
            SELECT 1 FROM tasks WHERE counterparty_id=$id
            UNION ALL SELECT 1 FROM object_links WHERE $purge AND (target_id=$id OR source_id=$id)
            UNION ALL SELECT 1 FROM personal_contacts WHERE id=$id AND json_array_length(profile,'$.agreements')>0
            LIMIT 1
            """, tx, ("$id", id.ToString("D")), ("$purge", permanent));
        var inventory = Stored(_database.Connection, tx).Data;
        if (check.ExecuteScalar() is not null || inventory.Suppliers.Any(s => s.ContactId == id &&
            inventory.Movements.Any(m => m.SupplierId == s.Id || m.Lines.Any(l => l.SupplierId == s.Id))))
            throw new ArgumentException("Контрагент используется в связях, договорах или складских документах. Сначала уберите зависимости.");
    }

    internal DesktopContact SaveParty(DesktopContact contact) => Locked(() =>
    {
        contact.Profile.Validate();
        var create = contact.Id == Guid.Empty;
        var id = create ? Guid.NewGuid() : contact.Id;
        var name = contact.DisplayName.Trim();
        if (name.Length is < 1 or > 300 || contact.Notes?.Length > 20000)
            throw new ArgumentException("Проверьте название и заметки.");
        using var command = Command(create ? """
            INSERT INTO personal_contacts(id,version,first_name,display_name,notes,profile,updated_at)
            VALUES($id,1,$first,$name,$notes,$profile,$now)
            """ : """
            UPDATE personal_contacts SET version=version+1,display_name=$name,notes=$notes,profile=$profile,updated_at=$now
            WHERE id=$id AND version=$version AND lifecycle='active'
            """, null, ("$id", id.ToString("D")), ("$version", contact.Version),
            ("$first", CounterpartyProfile.ShortName(name)), ("$name", name), ("$notes", contact.Notes),
            ("$profile", contact.Profile.Serialize()), ("$now", Instant(_clock.GetUtcNow())));
        if (command.ExecuteNonQuery() != 1) throw new PersonalVersionConflictException();
        return Contacts().Single(c => c.Id == id);
    });
}
