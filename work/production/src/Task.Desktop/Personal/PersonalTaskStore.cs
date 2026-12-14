using System.Globalization;
using Task.Desktop.Analytics;
using Microsoft.Data.Sqlite;
using Task.Desktop.TaskApi;
using Task.Desktop.ViewModels;
using Task.Domain;

namespace Task.Desktop.Personal;

internal sealed class PersonalVersionConflictException : Exception;
internal sealed class PersonalTaskNotFoundException : Exception;
internal sealed class PersonalTransitionException : Exception;

/// <summary>Local task transactions. No corporate identity, cache or permissions.</summary>
public sealed partial class PersonalTaskStore : IDisposable
{
    private readonly PersonalDatabase _database;
    private readonly PersonalStoreOwnership _ownership;
    private readonly bool _ownsLease;
    private readonly object _gate = new();
    private bool _disposed;
    private readonly Guid _actor;
    private readonly TimeProvider _clock;
    public Guid LocalActorId => _actor;
    private const string Columns = "id,version,created_at,updated_at,title,description,status,priority,start_at,deadline,scheduled_date,start_time,time_zone,duration,project_id,parent_task_id,counterparty_id,completed_at,deadline_date,deadline_zone,deadline_reminder_offset,deadline_reminder_time,planning_month,calendar_note_date,scheduled_end_date";

    public PersonalTaskStore(PersonalDataPaths paths, TimeProvider? clock = null) : this(paths, clock, null) { }
    internal PersonalTaskStore(PersonalDataPaths paths, TimeProvider? clock, PersonalStoreOwnership? ownership, Action<string>? fault = null, bool restoring = false)
    {
        _ownership = ownership ?? PersonalStoreOwnership.Acquire(paths);
        _ownsLease = ownership is null;
        _ownership.Verify(paths);
        _clock = clock ?? TimeProvider.System;
        try
        {
            _database = new(paths, fault, restoring);
            using var command = Command("SELECT value FROM personal_metadata WHERE key='PersonalActorId';");
            _actor = Guid.Parse((string)command.ExecuteScalar()!);
            InitializeDeadlineReminders();
        }
        catch { _database?.Dispose(); if (_ownsLease) _ownership.Dispose(); throw; }
    }

    internal void Snapshot(string destination) => Locked(() =>
    {
        using var target = PersonalDatabaseValidation.Open(destination, SqliteOpenMode.ReadWriteCreate);
        _database.Connection.BackupDatabase(target);
        return true;
    });
    internal void LimitPagesForTest() => Locked(() =>
    {
        using var command = Command("PRAGMA page_count;");
        var count = command.ExecuteScalar();
        command.CommandText = $"PRAGMA max_page_count={count};";
        command.ExecuteNonQuery(); return true;
    });

    private SqliteCommand Command(string sql, SqliteTransaction? transaction = null, params (string, object?)[] parameters)
    {
        var command = _database.Connection.CreateCommand();
        command.CommandText = sql; command.Transaction = transaction;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
    private T Locked<T>(Func<T> action)
    {
        lock (_gate) { ObjectDisposedException.ThrowIf(_disposed, this); return action(); }
    }
    private static string? Instant(DateTimeOffset? value) => value?.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset? ReadInstant(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : DateTimeOffset.Parse(reader.GetString(index), CultureInfo.InvariantCulture);
    private static Guid? ReadId(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : Guid.Parse(reader.GetString(index));
    private const string Relation = ", (SELECT series_id FROM personal_occurrences WHERE task_id=tasks.id)";
    private DesktopTaskDto Read(SqliteDataReader r) => new(
        Guid.Parse(r.GetString(0)), Guid.Empty, r.GetInt64(1), ReadInstant(r, 2), ReadInstant(r, 3),
        r.GetString(4), _actor, (DesktopTaskStatus)r.GetInt32(6), (DesktopTaskPriority)r.GetInt32(7),
        ReadInstant(r, 8), ReadInstant(r, 9), [], [], r.FieldCount > 25 ? ReadId(r, 25) : null,
        new TaskCardContent
        {
            Description = r.IsDBNull(5) ? null : r.GetString(5),
            DeadlineDate = r.IsDBNull(18) ? null : DateOnly.Parse(r.GetString(18), CultureInfo.InvariantCulture),
            DeadlineTimeZone = r.IsDBNull(19) ? null : r.GetString(19),
            DeadlineReminderOffsetMinutes = r.IsDBNull(20) ? null : r.GetInt32(20),
            DeadlineReminderTime = r.IsDBNull(21) ? null : r.GetString(21),
            PlanningMonth = r.IsDBNull(22) ? null : r.GetString(22),
            ScheduledEndDate = r.IsDBNull(24) ? null : DateOnly.Parse(r.GetString(24), CultureInfo.InvariantCulture),
            ScheduledDate = r.IsDBNull(10) ? null : DateOnly.Parse(r.GetString(10), CultureInfo.InvariantCulture),
            StartTimeLocal = r.IsDBNull(11) ? null : TimeOnly.Parse(r.GetString(11), CultureInfo.InvariantCulture),
            ScheduleTimeZone = r.IsDBNull(12) ? null : r.GetString(12),
            PlannedDurationMinutes = r.IsDBNull(13) ? null : r.GetInt32(13),
            ProjectId = ReadId(r, 14),
            ParentTaskId = ReadId(r, 15),
            PrimaryCounterpartyObjectId = ReadId(r, 16),
        }, ReadInstant(r, 17))
    { CalendarNoteDate = r.IsDBNull(23) ? null : DateOnly.Parse(r.GetString(23), CultureInfo.InvariantCulture) };

    private DesktopTaskDto? Get(Guid id, SqliteTransaction? tx)
    {
        using var command = Command($"SELECT {Columns}{Relation} FROM tasks WHERE id=$id AND archived_at IS NULL AND trashed_at IS NULL;", tx, ("$id", id.ToString("D")));
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }
    public DesktopTaskDto? Get(Guid id) => Locked(() => Get(id, null));
    public IReadOnlyList<DesktopTaskDto> List() => List(false);

    internal IReadOnlyList<DesktopTaskDto> List(bool includeLinkedFolders) => Locked<IReadOnlyList<DesktopTaskDto>>(() =>
    {
        const string folders = """
            , (SELECT json_group_array(json_object('Id', c.id, 'Name', c.name) ORDER BY c.name,c.id)
               FROM object_links l JOIN personal_catalog c ON c.id=l.target_id AND c.lifecycle='active'
               WHERE l.source_id=tasks.id AND l.link_type='task_file' AND c.item_type='folder_reference')
            """;
        using var command = Command($"SELECT {Columns}{Relation}{(includeLinkedFolders ? folders : "")} FROM tasks WHERE archived_at IS NULL AND trashed_at IS NULL ORDER BY created_at DESC,id;");
        using var reader = command.ExecuteReader(); var tasks = new List<DesktopTaskDto>();
        while (reader.Read())
        {
            var task = Read(reader);
            if (includeLinkedFolders)
                task = task with { LinkedFolders = System.Text.Json.JsonSerializer.Deserialize<Task.Application.TaskFolderReference[]>(reader.GetString(26)) };
            tasks.Add(task);
        }
        return tasks;
    });

    private void Validate(DesktopTaskDto task, SqliteTransaction tx)
    {
        _ = TaskRules.NormalizeTitle(task.Title);
        if (!Enum.IsDefined(task.Priority)) throw new ArgumentException("Unknown priority.");
        _ = TaskSchedule.Create(task.StartAtUtc, task.DeadlineAtUtc);
        var card = task.Card ?? new();
        if (card.DeadlineDate is not null && task.DeadlineAtUtc is not null) throw new ArgumentException("Выберите дату срока или точный срок.");
        card.Validate(task.StartAtUtc, allowEarlierAmbiguousInstant: true);
        if (card.RequesterUserId is not null || card.AssigneeIds.Count != 0 || card.WatcherIds.Count != 0)
            throw new ArgumentException("Corporate participants are unavailable in Personal.");
        if (Get(task.Id, tx)?.Card?.ProjectId != card.ProjectId) ValidateProjectLink(card.ProjectId, tx);
        if (card.PrimaryCounterpartyObjectId is { } party && Get(task.Id, tx)?.Card?.PrimaryCounterpartyObjectId != party)
        {
            using var check = Command("SELECT 1 FROM personal_contacts WHERE id=$id AND lifecycle='active';", tx, ("$id", party.ToString("D")));
            if (check.ExecuteScalar() is null) throw new ArgumentException("Контрагент недоступен.");
        }
        if (card.ParentTaskId is { } parentId)
        {
            var parent = Get(parentId, tx);
            if (parent is null || parentId == task.Id || parent.Card?.ParentTaskId is not null || TaskRules.IsTerminal((TaskWorkStatus)parent.Status))
                throw new ArgumentException("Subtasks require an active top-level parent.");
            using var children = Command("SELECT 1 FROM tasks WHERE parent_task_id=$id LIMIT 1;", tx, ("$id", task.Id.ToString("D")));
            if (children.ExecuteScalar() is not null) throw new ArgumentException("Only one subtask level is supported.");
        }
    }
    private void Save(DesktopTaskDto task, SqliteTransaction tx, bool create)
    {
        var card = task.Card ?? new();
        var sql = create
            ? $"INSERT INTO tasks ({Columns}) VALUES ($id,$version,$created,$updated,$title,$description,$status,$priority,$start,$deadline,$date,$time,$zone,$duration,$project,$parent,$counterparty,$completed,$deadlineDate,$deadlineZone,$reminderOffset,$reminderTime,$month,$calendarNoteDate,$endDate);"
            : "UPDATE tasks SET planning_month=$month,calendar_note_date=$calendarNoteDate,version=$version,updated_at=$updated,title=$title,description=$description,status=$status,priority=$priority,start_at=$start,deadline=$deadline,scheduled_date=$date,scheduled_end_date=$endDate,start_time=$time,time_zone=$zone,duration=$duration,project_id=$project,parent_task_id=$parent,counterparty_id=$counterparty,completed_at=$completed,deadline_date=$deadlineDate,deadline_zone=$deadlineZone,deadline_reminder_offset=COALESCE($reminderOffset,deadline_reminder_offset) WHERE id=$id AND version=$expected;";
        using var command = Command(sql, tx,
            ("$id", task.Id.ToString("D")), ("$version", task.Version), ("$expected", task.Version - 1),
            ("$created", Instant(task.CreatedAtUtc)), ("$updated", Instant(task.UpdatedAtUtc)),
            ("$title", task.Title), ("$description", card.Description), ("$status", (int)task.Status), ("$priority", (int)task.Priority),
            ("$start", Instant(task.StartAtUtc)), ("$deadline", Instant(task.DeadlineAtUtc)),
            ("$month", card.PlanningMonth),
            ("$calendarNoteDate", task.CalendarNoteDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$endDate", card.ScheduledEndDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$date", card.ScheduledDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$time", card.StartTimeLocal?.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture)),
            ("$zone", card.ScheduleTimeZone), ("$duration", card.PlannedDurationMinutes),
            ("$project", card.ProjectId?.ToString("D")), ("$parent", card.ParentTaskId?.ToString("D")),
            ("$deadlineDate", card.DeadlineDate?.ToString("yyyy-MM-dd")), ("$deadlineZone", card.DeadlineTimeZone), ("$reminderTime", card.DeadlineReminderTime), ("$reminderOffset", card.DeadlineReminderOffsetMinutes),
            ("$counterparty", card.PrimaryCounterpartyObjectId?.ToString("D")), ("$completed", Instant(task.CompletedAtUtc)));
        if (command.ExecuteNonQuery() != 1) throw new PersonalVersionConflictException();
        ReconcileDeadlineReminder(task.Id, tx);
    }

    internal Action<UsageEvent>? Usage { get; init; }

    private sealed record CalendarNoteCreateCommand(DesktopCreateTaskCommand Task, DateOnly Date);
    public DesktopTaskDto Create(DesktopCreateTaskCommand input) => CreateCore(input, null);
    public DesktopTaskDto CreateCalendarNote(DesktopCreateTaskCommand input, DateOnly date) => CreateCore(input, date);
    private DesktopTaskDto CreateCore(DesktopCreateTaskCommand input, DateOnly? calendarNoteDate) => Locked(() =>
    {
        var now = _clock.GetUtcNow();
        var card = calendarNoteDate is null ? input.Card ?? new() : (input.Card ?? new()) with { ScheduledDate = null, ScheduledEndDate = null, StartTimeLocal = null, ScheduleTimeZone = null };
        var task = new DesktopTaskDto(Guid.NewGuid(), Guid.Empty, 1, now, now, TaskRules.NormalizeTitle(input.Title), _actor,
            DesktopTaskStatus.New, input.Priority, calendarNoteDate is null ? input.StartAtUtc : null, input.DeadlineAtUtc, [], [], null, card)
        { CalendarNoteDate = calendarNoteDate };
        using var tx = _database.Connection.BeginTransaction();
        if (calendarNoteDate is { } date)
        {
            var replay = ReplayTaskCommand(input.IdempotencyKey, new CalendarNoteCreateCommand(input, date), tx); if (replay is not null) { tx.Commit(); return replay; }
            Validate(task, tx); Save(task, tx, true); var saved = Get(task.Id, tx)!; CompleteTaskCommand(input.IdempotencyKey, new CalendarNoteCreateCommand(input, date), saved, tx); tx.Commit();
            UsageInstrumentation.Record(Usage, UsageEvent.TaskCreated);
            return saved;
        }
        var ordinaryReplay = ReplayTaskCommand(input.IdempotencyKey, input, tx); if (ordinaryReplay is not null) { tx.Commit(); return ordinaryReplay; }
        Validate(task, tx); Save(task, tx, true); var ordinarySaved = Get(task.Id, tx)!; CompleteTaskCommand(input.IdempotencyKey, input, ordinarySaved, tx); tx.Commit();
        UsageInstrumentation.Record(Usage, UsageEvent.TaskCreated);
        return ordinarySaved;
    });
    private DesktopTaskDto Current(Guid id, long version, SqliteTransaction tx)
    {
        var task = Get(id, tx) ?? throw new PersonalTaskNotFoundException();
        if (task.Version != version) throw new PersonalVersionConflictException();
        if (TaskRules.IsTerminal((TaskWorkStatus)task.Status)) throw new PersonalTransitionException();
        return task;
    }
    public DesktopTaskDto Patch(DesktopPatchTaskCommand input) => Locked(() =>
    {
        using var tx = _database.Connection.BeginTransaction();
        var replay = ReplayTaskCommand(input.IdempotencyKey, input, tx); if (replay is not null) { tx.Commit(); return replay; }
        var old = Current(input.Id, input.ExpectedVersion, tx);
        var task = old with
        {
            Title = input.Title.IsSpecified ? TaskRules.NormalizeTitle(input.Title.Value!) : old.Title,
            Priority = input.Priority.IsSpecified ? input.Priority.Value : old.Priority,
            StartAtUtc = input.StartAtUtc.IsSpecified ? input.StartAtUtc.Value : old.StartAtUtc,
            DeadlineAtUtc = input.DeadlineAtUtc.IsSpecified ? input.DeadlineAtUtc.Value : old.DeadlineAtUtc,
            Card = (old.Card ?? new()).Apply(input.CardPatch),
            Version = checked(old.Version + 1),
            UpdatedAtUtc = _clock.GetUtcNow(),
            // A title/priority-only edit is still a note. Any actual card or schedule
            // edit promotes it to an ordinary task.
            CalendarNoteDate = old.CalendarNoteDate is not null
                && input.CardPatch is null && !input.StartAtUtc.IsSpecified && !input.DeadlineAtUtc.IsSpecified
                    ? old.CalendarNoteDate : null,
        };
        if (old.DeadlineAtUtc != task.DeadlineAtUtc || old.Card?.DeadlineDate != task.Card?.DeadlineDate
            || old.Card?.DeadlineTimeZone != task.Card?.DeadlineTimeZone || old.Card?.DeadlineReminderOffsetMinutes != task.Card?.DeadlineReminderOffsetMinutes)
        {
            using var clear = Command("UPDATE tasks SET deadline_suppressed_due=NULL WHERE id=$id;", tx, ("$id", task.Id.ToString("D")));
            clear.ExecuteNonQuery();
        }
        Validate(task, tx); Save(task, tx, false); var saved = Get(task.Id, tx)!; CompleteTaskCommand(input.IdempotencyKey, input, saved, tx); tx.Commit();
        UsageInstrumentation.RecordPatchedTask(Usage, old, saved);
        return saved;
    });
    public DesktopTaskDto Transition(DesktopTransitionTaskCommand input) => Locked(() =>
    {
        using var tx = _database.Connection.BeginTransaction(); var old = Current(input.Id, input.ExpectedVersion, tx);
        if (!TaskRules.CanTransition((TaskWorkStatus)old.Status, (TaskWorkStatus)input.TargetStatus)) throw new PersonalTransitionException();
        var now = _clock.GetUtcNow();
        var task = old with
        {
            Status = input.TargetStatus,
            Version = checked(old.Version + 1),
            UpdatedAtUtc = now,
            CompletedAtUtc = input.TargetStatus == DesktopTaskStatus.Completed ? now : null,
            // Status changes leave the inbox too; retain its intended day as an
            // ordinary date-only schedule rather than dropping it.
            Card = old.CalendarNoteDate is { } noteDate ? (old.Card ?? new()) with { ScheduledDate = noteDate } : old.Card,
            CalendarNoteDate = null,
        };
        Save(task, tx, false); var saved = Get(task.Id, tx)!; tx.Commit();
        if (saved.Status == DesktopTaskStatus.Completed) UsageInstrumentation.Record(Usage, UsageEvent.TaskCompleted);
        return saved;
    });

    public IReadOnlyList<TaskWorkspaceItem> Checklist(Guid taskId) => Locked<IReadOnlyList<TaskWorkspaceItem>>(() =>
    {
        using var command = Command("SELECT id,text,completed FROM checklist WHERE task_id=$task ORDER BY sort_order,id;", null, ("$task", taskId.ToString("D")));
        using var reader = command.ExecuteReader(); var items = new List<TaskWorkspaceItem>();
        while (reader.Read()) items.Add(new(Guid.Parse(reader.GetString(0)), null, reader.GetString(1), reader.GetBoolean(2)));
        return items;
    });
    public DesktopTaskDto WriteChecklist(Guid taskId, long version, Guid? itemId, string? text, bool? completed, bool remove) => Locked(() =>
    {
        if (itemId is null && (string.IsNullOrWhiteSpace(text) || text.Trim().Length > 2000)) throw new ArgumentException("Checklist text must contain 1 to 2000 characters.");
        using var tx = _database.Connection.BeginTransaction(); var task = Current(taskId, version, tx);
        var sql = itemId is null ? "INSERT INTO checklist VALUES ($id,$task,$text,0,COALESCE((SELECT MAX(sort_order)+1 FROM checklist WHERE task_id=$task),0));"
            : remove ? "DELETE FROM checklist WHERE id=$id AND task_id=$task;"
            : "UPDATE checklist SET completed=$completed WHERE id=$id AND task_id=$task;";
        using var command = Command(sql, tx, ("$id", (itemId ?? Guid.NewGuid()).ToString("D")), ("$task", taskId.ToString("D")), ("$text", text?.Trim()), ("$completed", completed == true ? 1 : 0));
        if (command.ExecuteNonQuery() != 1) throw new PersonalTaskNotFoundException();
        var updated = task with { Version = checked(task.Version + 1), UpdatedAtUtc = _clock.GetUtcNow() };
        Save(updated, tx, false); tx.Commit(); return updated;
    });
    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; try { _database.Dispose(); } finally { if (_ownsLease) _ownership.Dispose(); } }
    }
}
