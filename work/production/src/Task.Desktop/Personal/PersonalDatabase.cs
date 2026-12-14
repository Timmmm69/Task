using System.IO;
using Microsoft.Data.Sqlite;

namespace Task.Desktop.Personal;

/// <summary>Owns one non-pooled connection. Unknown databases are never reset.</summary>
internal sealed class PersonalDatabase : IDisposable
{
    internal const int ApplicationId = 0x54534B50;
    internal const int CurrentSchemaVersion = 12;
    internal SqliteConnection Connection { get; }

    public PersonalDatabase(PersonalDataPaths paths, Action<string>? fault = null, bool restoring = false, int targetVersion = CurrentSchemaVersion)
    {
        if (targetVersion is < 1 or > CurrentSchemaVersion) throw new ArgumentOutOfRangeException(nameof(targetVersion));
        Directory.CreateDirectory(paths.DirectoryPath);
        if (!restoring && File.Exists(Path.Combine(paths.DirectoryPath, "restore-pending.json")))
            throw new InvalidDataException("Восстановление прервано. Выберите safety copy или резервную копию; обе базы сохранены.");
        if (File.Exists(paths.DatabasePath))
        {
            var oldVersion = PersonalDatabaseValidation.ValidateFile(paths.DatabasePath);
            if (oldVersion > targetVersion) throw new InvalidOperationException("Неподдерживаемая версия Personal DB. База сохранена.");
            if (oldVersion < targetVersion)
            {
                var recovery = Path.Combine(paths.DirectoryPath, "recovery");
                Directory.CreateDirectory(recovery);
                var safety = Path.Combine(recovery, $"migration-v{oldVersion}-{Guid.NewGuid():N}.db");
                using var source = PersonalDatabaseValidation.Open(paths.DatabasePath, SqliteOpenMode.ReadOnly);
                using (var destination = PersonalDatabaseValidation.Open(safety, SqliteOpenMode.ReadWriteCreate)) source.BackupDatabase(destination);
                PersonalDatabaseValidation.ValidateFile(safety);
            }
        }
        Connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = paths.DatabasePath,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 5,
        }.ToString());
        try
        {
            Connection.Open();
            Connection.CreateFunction<string?, string, bool>("personal_contains",
                (text, query) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true, isDeterministic: true);
            using var settings = Connection.CreateCommand();
            settings.CommandText = "PRAGMA synchronous=FULL;";
            settings.ExecuteNonQuery();
            Migrate(fault, targetVersion);
            PersonalDatabaseValidation.Validate(Connection);
            settings.CommandText = "PRAGMA journal_mode=DELETE;";
            if (!string.Equals(settings.ExecuteScalar()?.ToString(), "delete", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Personal DB journal mode unavailable.");
        }
        catch { Connection.Dispose(); throw; }
    }

    private void Migrate(Action<string>? fault, int targetVersion)
    {
        using var transaction = Connection.BeginTransaction();
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(command.ExecuteScalar());
        command.CommandText = "PRAGMA application_id;";
        var appId = Convert.ToInt32(command.ExecuteScalar());
        if (version > targetVersion || version < 0 || (version > 0 && appId != ApplicationId))
            throw new InvalidOperationException("Unsupported Personal database schema. The database has been preserved.");
        if (version == 0)
        {
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%';";
            if (appId != 0 || Convert.ToInt32(command.ExecuteScalar()) != 0)
                throw new InvalidOperationException("Unrecognized database. The database has been preserved.");
            command.CommandText = """
                CREATE TABLE personal_metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE tasks (
                    id TEXT PRIMARY KEY, version INTEGER NOT NULL CHECK(version > 0),
                    created_at TEXT NOT NULL, updated_at TEXT NOT NULL,
                    title TEXT NOT NULL, description TEXT,
                    status INTEGER NOT NULL CHECK(status BETWEEN 0 AND 4),
                    priority INTEGER NOT NULL CHECK(priority BETWEEN 0 AND 3),
                    start_at TEXT, deadline TEXT, scheduled_date TEXT, start_time TEXT,
                    time_zone TEXT, duration INTEGER,
                    project_id TEXT, parent_task_id TEXT REFERENCES tasks(id), counterparty_id TEXT,
                    completed_at TEXT, archived_at TEXT, trashed_at TEXT);
                CREATE INDEX tasks_parent ON tasks(parent_task_id);
                """;
            command.ExecuteNonQuery();
            command.CommandText = "INSERT INTO personal_metadata VALUES ('PersonalActorId', $actor);";
            command.Parameters.AddWithValue("$actor", Guid.NewGuid().ToString("D"));
            command.ExecuteNonQuery();
            command.Parameters.Clear();
            command.CommandText = $"PRAGMA application_id={ApplicationId}; PRAGMA user_version=1;";
            command.ExecuteNonQuery();
            version = 1;
        }
        if (version == 1 && targetVersion >= 2)
        {
            command.CommandText = """
                CREATE TABLE checklist (
                    id TEXT PRIMARY KEY, task_id TEXT NOT NULL REFERENCES tasks(id),
                    text TEXT NOT NULL, completed INTEGER NOT NULL CHECK(completed IN (0,1)),
                    sort_order INTEGER NOT NULL);
                CREATE INDEX checklist_task ON checklist(task_id, sort_order, id);
                PRAGMA user_version=2;
                """;
            command.ExecuteNonQuery();
            version = 2;
        }
        if (version == 2 && targetVersion >= 3)
        {
            command.CommandText = PersonalPlanningMigration.Sql;
            command.ExecuteNonQuery();
            version = 3;
        }
        if (version == 3 && targetVersion >= 4)
        {
            command.CommandText = PersonalWorkspaceMigration.Sql;
            command.ExecuteNonQuery();
            version = 4;
        }
        if (version == 4 && targetVersion >= 5)
        {
            command.CommandText = PersonalDeadlineMigration.Sql;
            command.ExecuteNonQuery();
            version = 5;
        }
        if (version == 5 && targetVersion >= 6)
        {
            command.CommandText = """
                ALTER TABLE tasks ADD COLUMN planning_month TEXT CHECK(
                    planning_month GLOB '[0-9][0-9][0-9][0-9]-[0-9][0-9]'
                    AND substr(planning_month,1,4) <> '0000'
                    AND substr(planning_month,6,2) BETWEEN '01' AND '12');
                PRAGMA user_version=6;
                """;
            command.ExecuteNonQuery();
            version = 6;
        }
        if (version == 6 && targetVersion >= 7)
        {
            command.CommandText = "ALTER TABLE tasks ADD COLUMN calendar_note_date TEXT; PRAGMA user_version=7;";
            command.ExecuteNonQuery();
            version = 7;
        }
        if (version == 7 && targetVersion >= 8)
        {
            command.CommandText = "ALTER TABLE personal_events ADD COLUMN lifecycle TEXT NOT NULL DEFAULT 'active' CHECK(lifecycle IN ('active','trashed')); PRAGMA user_version=8;";
            command.ExecuteNonQuery();
            version = 8;
        }
        if (version == 8 && targetVersion >= 9)
        {
            command.CommandText = "ALTER TABLE personal_contacts ADD COLUMN profile TEXT NOT NULL DEFAULT '{}'; PRAGMA user_version=9;";
            command.ExecuteNonQuery();
            PersonalTaskStore.MigrateSuppliers(Connection, transaction);
            version = 9;
        }
        if (version == 9 && targetVersion >= 10)
        {
            command.CommandText = PersonalWorkspaceMigration.WebLinks;
            command.ExecuteNonQuery();
            version = 10;
        }
        if (version == 10 && targetVersion >= 11)
        {
            command.CommandText = """
                ALTER TABLE tasks ADD COLUMN scheduled_end_date TEXT
                    CHECK (scheduled_end_date IS NULL OR (scheduled_date IS NOT NULL AND scheduled_end_date >= scheduled_date));
                PRAGMA user_version=11;
                """;
            command.ExecuteNonQuery();
            version = 11;
        }
        if (version == 11 && targetVersion >= 12)
        {
            command.CommandText = "CREATE TABLE personal_event_series(id TEXT PRIMARY KEY, state TEXT NOT NULL); PRAGMA user_version=12;";
            command.ExecuteNonQuery();
        }
        command.CommandText = "SELECT value FROM personal_metadata WHERE key='PersonalActorId';";
        if (!Guid.TryParse(command.ExecuteScalar()?.ToString(), out var actor) || actor == Guid.Empty)
            throw new InvalidOperationException("Personal database metadata is invalid. The database has been preserved.");
        fault?.Invoke("migration-commit");
        transaction.Commit();
    }

    public void Dispose() => Connection.Dispose();
}
