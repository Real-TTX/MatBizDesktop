using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Shell;
using MatBiz.Core.Models;
using Microsoft.Data.Sqlite;

namespace MatBiz.Core.Infrastructure;

/// <summary>Whose copies a cache file holds. Any other account, address or company never reads it.</summary>
internal sealed record CacheOwner(Guid ConnectionId, Guid CompanyId, Guid? AccountId, string Server);

/// <summary>What became different in a cache: the record as JSON, or null when it is gone.</summary>
internal sealed record CacheEdit(string Type, Guid Id, string? Json);

/// <summary>A record whose newest state is still to be fetched from its module.</summary>
internal sealed record MissingRecord(string Module, string Type, Guid Id, long Revision);

/// <summary>A record as it goes into the file.</summary>
internal sealed record StoredRecord(string Module, string Type, Guid Id, long Revision, string Json);

/// <summary>A record the stream only named; <paramref name="Note"/> is what this client wrote down about it.</summary>
internal sealed record NamedRecord(Guid Id, long Revision, string? Note);

/// <summary>The file of a cache failed. <see cref="IsBroken"/>: its content is damaged, a new file helps; else the disk or a lock.</summary>
internal sealed class CacheStoreException(SqliteException inner) : Exception($"SQLite {inner.SqliteErrorCode}", inner)
{
    public bool IsBroken { get; } = CacheStore.IsDamage(inner);
}

/// <summary>
/// The cache of one company of one connection: a SQLite file <c>cache/&lt;connection&gt;/&lt;company&gt;.db</c> (WAL, one user at a time) with the records as the server sent them. It is a copy for
/// reading and never the truth: a file that is damaged, of another version or of somebody else is deleted and filled again, and where no file can be used the cache lives in memory until the
/// program ends. Every answer of the server is one transaction, its cursor included, so the cache never says it has more than it has. No key, no password is ever in it.
/// </summary>
internal sealed class CacheStore : IDisposable
{
    /// <summary>The version of the tables and of what stands in them; another one in a file makes MatBiz fill it again.</summary>
    internal const string Schema = "1";

    private const string CursorKey = "cursor";
    private const string LastSyncKey = "last-sync";
    private const string MeKey = "me";
    private const string ServerVersionKey = "server-version";
    private const string MenuKey = "menu";
    private const string LookupsKey = "lookups";

    /// <summary>The files somebody works with; whoever opens or deletes one holds it.</summary>
    private static readonly HashSet<string> InUse = new(StringComparer.OrdinalIgnoreCase);

    private readonly Lock _gate = new();
    private readonly SqliteConnection _connection;
    private readonly string? _path;
    private readonly Dictionary<(string Type, Guid Id), OwnChange> _own = [];
    private long _moment;
    private bool _isClosed;

    private CacheStore(SqliteConnection connection, string? path)
    {
        (_connection, _path) = (connection, path);
        Cursor = Read(connection, CursorKey);
        LastSync = DateTimeOffset.TryParse(Read(connection, LastSyncKey), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var moment) ? moment : null;
    }

    /// <summary>Where the next question to the server starts; null: from the beginning.</summary>
    public string? Cursor { get; private set; }

    /// <summary>When everything the server had was here, as the file knows it; null: never, or not since it is filled again.</summary>
    public DateTimeOffset? LastSync { get; private set; }

    /// <summary>No file could be used: what is here goes with the program.</summary>
    public bool IsInMemory => _path is null;

    // ---------------------------------------------------------------------------------------------------------------- files

    internal static string FolderOf(Guid connection) => Path.Combine(AppPaths.CacheDirectory, connection.ToString("D"));

    internal static string FileOf(Guid connection, Guid company) => Path.Combine(FolderOf(connection), company.ToString("D") + ".db");

    /// <summary>Where the files of the documents of this company lie (<see cref="DocumentFiles"/>): they go when the cache goes. Null: it lives in memory, and nothing of it stays on the disk.</summary>
    public string? Files => _path is null ? null : FilesBeside(_path);

    /// <summary>
    /// Opens the cache of <paramref name="owner"/>, a new one when there is none that fits. <paramref name="discard"/> starts with an empty file, <paramref name="inMemory"/> without one.
    /// </summary>
    public static CacheStore Open(CacheOwner owner, bool discard = false, bool inMemory = false)
    {
        lock (InUse)
        {
            var path = FileOf(owner.ConnectionId, owner.CompanyId);
            if (!inMemory && InUse.Add(path))
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    if (discard)
                    {
                        DeleteFile(path);
                    }

                    return new CacheStore(OpenFile(path, owner), path);
                }
                catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
                {
                    InUse.Remove(path);
                    Log.Warning($"The cache has no file this time: {Reason(exception)}");
                }
            }

            var memory = NewConnection(":memory:", SqliteOpenMode.Memory);
            memory.Open();
            Fill(memory, owner);
            return new CacheStore(memory, null);
        }
    }

    /// <summary>
    /// The answer of <c>GET me</c> the cache of <paramref name="owner"/> remembers, for a start without the server: what the person may see. Null when there is none, or none of this owner.
    /// </summary>
    public static MeDto? ReadMe(CacheOwner owner) => ReadRemembered(owner).Me;

    /// <summary><see cref="ReadMe"/>, the menu the server gave this person last (<see cref="SetMenu"/>) and what the forms offer (<see cref="SetLookups"/>); null when there is none.</summary>
    public static (MeDto? Me, MenuDto? Menu, LookupData? Lookups) ReadRemembered(CacheOwner owner)
    {
        lock (InUse)
        {
            var path = FileOf(owner.ConnectionId, owner.CompanyId);
            if (!File.Exists(path))
            {
                return default;
            }

            try
            {
                using var connection = NewConnection(path, SqliteOpenMode.ReadWrite);
                connection.Open();
                Execute(connection, "PRAGMA busy_timeout = 1000");
                var me = IsOf(connection, owner) && Read(connection, MeKey) is { } json ? JsonSerializer.Deserialize(json, MatBizJson.Default.MeDto) : null;
                return me?.Company?.Id == owner.CompanyId
                    ? (me, Remembered(Read(connection, MenuKey), ShellJson.Default.MenuDto), Remembered(Read(connection, LookupsKey), LookupJson.Default.LookupData))
                    : default;
            }
            catch (Exception exception) when (exception is SqliteException or JsonException or IOException)
            {
                return default; // the cache is opened a moment later and says what is wrong
            }

            static T? Remembered<T>(string? json, JsonTypeInfo<T> type)
                where T : class
            {
                try
                {
                    return json is null ? null : JsonSerializer.Deserialize(json, type);
                }
                catch (JsonException)
                {
                    return null; // the pages do without until the server gives it again
                }
            }
        }
    }

    /// <summary>Deletes what is cached of a connection, but the file somebody works with (it belongs to who is signed in now) and those of the companies in <paramref name="kept"/>.</summary>
    public static void DeleteAll(Guid connection, IReadOnlySet<Guid>? kept = null)
    {
        lock (InUse)
        {
            var folder = FolderOf(connection);
            try
            {
                if (!Directory.Exists(folder))
                {
                    return;
                }

                foreach (var path in Free(folder).Where(path => CompanyOf(path) is not { } company || kept?.Contains(company) != true))
                {
                    DeleteFile(path);
                }

                if (!Directory.EnumerateFiles(folder, "*.db").Any())
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // the next start tries again (DeleteOrphans), and nobody else ever reads it (CacheOwner)
                Log.Warning($"A cache could not be deleted: {Reason(exception)}");
            }
        }
    }

    /// <summary>Deletes what nobody reads any more because MatBiz ended or a file was locked at the time: the caches of connections that are gone, and those of the account a connection had before.</summary>
    public static void DeleteOrphans(Func<IEnumerable<Connection>> connections)
    {
        try
        {
            if (!Directory.Exists(AppPaths.CacheDirectory))
            {
                return;
            }

            // the folders first: a connection that is made meanwhile is in the list by then
            var folders = Directory.EnumerateDirectories(AppPaths.CacheDirectory).Select(Path.GetFileName).ToList();
            var known = connections().ToDictionary(connection => connection.Id);
            foreach (var name in folders)
            {
                if (!Guid.TryParse(name, out var id))
                {
                    continue;
                }

                if (known.TryGetValue(id, out var connection))
                {
                    DeleteForeign(connection);
                }
                else
                {
                    DeleteAll(id);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The caches could not be looked through: {Reason(exception)}");
        }
    }

    private static void DeleteForeign(Connection owner)
    {
        lock (InUse)
        {
            foreach (var path in Free(FolderOf(owner.Id)))
            {
                try
                {
                    if (CompanyOf(path) is { } company && !IsFileOf(path, new CacheOwner(owner.Id, company, owner.AccountId, owner.ServerUrl)))
                    {
                        DeleteFile(path);
                    }
                }
                catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
                {
                    Log.Warning($"A cache could not be looked at: {Reason(exception)}"); // whoever opens it finds out
                }
            }
        }
    }

    private static bool IsFileOf(string path, CacheOwner owner)
    {
        using var connection = NewConnection(path, SqliteOpenMode.ReadWrite);
        connection.Open();
        Execute(connection, "PRAGMA busy_timeout = 1000");
        return IsOf(connection, owner);
    }

    /// <summary>The files of a connection nobody works with.</summary>
    private static List<string> Free(string folder) => [.. Directory.EnumerateFiles(folder, "*.db").Where(path => !InUse.Contains(path))];

    private static Guid? CompanyOf(string path) => Guid.TryParse(Path.GetFileNameWithoutExtension(path), out var company) ? company : null;

    /// <summary>The bytes the cache of a company takes on the disk.</summary>
    public static long SizeOf(Guid connection, Guid company)
    {
        try
        {
            var path = FileOf(connection, company);
            return new[] { path, path + "-wal" }.Select(file => new FileInfo(file)).Where(file => file.Exists).Sum(file => file.Length);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    internal static bool IsDamage(SqliteException exception) => exception.SqliteErrorCode is 1 or 11 or 26; // SQLITE_ERROR (a table is missing), SQLITE_CORRUPT, SQLITE_NOTADB

    private static SqliteConnection OpenFile(string path, CacheOwner owner)
    {
        for (var isNew = false; ; isNew = true)
        {
            var connection = NewConnection(path, SqliteOpenMode.ReadWriteCreate);
            try
            {
                connection.Open();
                Execute(connection, "PRAGMA busy_timeout = 5000");
                Execute(connection, "PRAGMA journal_mode = WAL");
                Execute(connection, "PRAGMA synchronous = NORMAL"); // a power cut may take the last answers, the cursor with them: they come again
                if (IsOf(connection, owner))
                {
                    return connection;
                }

                if (IsEmpty(connection))
                {
                    Fill(connection, owner);
                    return connection;
                }

                connection.Dispose();
                Log.Info("A cache of another version or of another account is filled again");
            }
            catch (SqliteException exception) when (IsDamage(exception) && !isNew)
            {
                connection.Dispose();
                Log.Warning($"A damaged cache is filled again: {Reason(exception)}");
            }
            catch
            {
                connection.Dispose();
                throw;
            }

            if (isNew)
            {
                throw new IOException("A new cache file does not take what is written into it.");
            }

            DeleteFile(path);
        }
    }

    private static SqliteConnection NewConnection(string path, SqliteOpenMode mode) =>
        new(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());

    private static bool IsEmpty(SqliteConnection connection)
    {
        using var command = NewCommand(connection, "SELECT COUNT(*) FROM sqlite_master");
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0;
    }

    private static bool IsOf(SqliteConnection connection, CacheOwner owner)
    {
        using (var command = NewCommand(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('State', 'Record')"))
        {
            if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 2)
            {
                return false;
            }
        }

        return Read(connection, "schema") == Schema && Read(connection, "account") == AccountOf(owner) && Read(connection, "server") == owner.Server;
    }

    private static string AccountOf(CacheOwner owner) => owner.AccountId?.ToString("D") ?? "";

    private static void Fill(SqliteConnection connection, CacheOwner owner)
    {
        using var transaction = connection.BeginTransaction();
        Execute(connection, """
            CREATE TABLE Record (
              Module TEXT NOT NULL,
              Type TEXT NOT NULL,
              Id TEXT NOT NULL,
              Revision INTEGER NOT NULL,
              Json TEXT NULL,
              IsMissing INTEGER NOT NULL,
              ChangedAt TEXT NOT NULL,
              PRIMARY KEY (Module, Type, Id))
            """);
        Execute(connection, "CREATE INDEX RecordMissing ON Record (Type) WHERE IsMissing = 1");
        Execute(connection, "CREATE TABLE State (Key TEXT NOT NULL PRIMARY KEY, Value TEXT NOT NULL) WITHOUT ROWID");
        Write(connection, "schema", Schema);
        Write(connection, "account", AccountOf(owner));
        Write(connection, "server", owner.Server);
        transaction.Commit();
    }

    private static void DeleteFile(string path)
    {
        foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
        {
            File.Delete(file);
        }

        if (Directory.Exists(FilesBeside(path)))
        {
            Directory.Delete(FilesBeside(path), recursive: true);
        }
    }

    private static string FilesBeside(string path) => Path.Combine(Path.GetDirectoryName(path)!, "files", Path.GetFileNameWithoutExtension(path));

    private static string Reason(Exception exception) => exception is SqliteException sqlite ? $"SQLite {sqlite.SqliteErrorCode}" : exception.GetType().Name;

    // ---------------------------------------------------------------------------------------------------------------- the stream of the server

    /// <summary>Before a question to the server: what this computer changes from now on is newer than the answer.</summary>
    public long Ask()
    {
        lock (_gate)
        {
            return ++_moment;
        }
    }

    /// <summary>
    /// Takes an answer of <c>GET changes</c> in one transaction: its entries, and the cursor last. A record is never replaced by an older revision and never comes back from an answer that was
    /// made before it was deleted here. <paramref name="isFull"/>: everything that was here goes first, the time of the last sync too, until <see cref="SetSynced"/> says that all pages came. Returns what is different now.
    /// </summary>
    /// <param name="entries">The entries.</param>
    /// <param name="cursor">The cursor of the answer.</param>
    /// <param name="isFull">The answer starts from the beginning.</param>
    /// <param name="asked">What <see cref="Ask"/> said before the question.</param>
    public IReadOnlyList<CacheEdit> Apply(IReadOnlyList<ChangeEntryDto> entries, string cursor, bool isFull, long asked) => Change(edits =>
    {
        if (isFull)
        {
            // what was changed here after the question is not in the answer yet
            var own = _own.Where(change => change.Value is { IsDeleted: false } && change.Value.Moment > asked).Select(change => change.Key).ToHashSet();
            var kept = own.Select(key => ReadRow(key.Type, key.Id)).OfType<Row>().ToList();
            Run("DELETE FROM Record");
            Run("DELETE FROM State WHERE Key = $key", ("$key", LastSyncKey));
            foreach (var key in _own.Where(change => change.Value.Moment <= asked).Select(change => change.Key).ToList())
            {
                _own.Remove(key); // the server knew of it when it began anew (it may have been set up from a backup, where the deleted record is back)
            }

            foreach (var row in kept)
            {
                Put(row.Module, row.Type, row.Id, row.Revision, row.Json, row.ChangedAt);
                edits.Add(new CacheEdit(row.Type, row.Id, row.Json));
            }
        }

        foreach (var entry in entries)
        {
            if (entry.Module is null || entry.Type is null)
            {
                continue; // nothing this client could name
            }

            if (entry.Deleted)
            {
                if (Run("DELETE FROM Record WHERE Module = $module AND Type = $type AND Id = $id AND Revision <= $revision",
                        ("$module", entry.Module), ("$type", entry.Type), ("$id", Text(entry.Id)), ("$revision", entry.Revision)) > 0)
                {
                    edits.Add(new CacheEdit(entry.Type, entry.Id, null));
                }
            }
            else if (!_own.TryGetValue((entry.Type, entry.Id), out var own) || !own.IsDeleted || entry.Revision > own.Revision)
            {
                var json = entry.Record is { ValueKind: JsonValueKind.Object } record ? record.GetRawText() : null;
                if (Put(entry.Module, entry.Type, entry.Id, entry.Revision, json, Text(entry.ChangedAt)) && json is not null)
                {
                    edits.Add(new CacheEdit(entry.Type, entry.Id, json));
                }
            }
        }

        Write(_connection, CursorKey, cursor);
        return () => (Cursor, LastSync) = (cursor, isFull ? null : LastSync);
    });

    /// <summary>The next question starts from the beginning.</summary>
    public void ForgetCursor() => Change(_ =>
    {
        Run("DELETE FROM State WHERE Key = $key", ("$key", CursorKey));
        return () => Cursor = null;
    });

    /// <summary>Everything the server had is here. One write: the sync does not do it every ten seconds.</summary>
    public void SetSynced(DateTimeOffset moment) => Change(_ =>
    {
        Write(_connection, LastSyncKey, Text(moment));
        return () => LastSync = moment;
    });

    /// <summary>Remembers who is signed in and what they may see, for a start without the server.</summary>
    public void SetMe(MeDto me) => Change(_ =>
    {
        Write(_connection, MeKey, JsonSerializer.Serialize(me, MatBizJson.Default.MeDto));
        Write(_connection, ServerVersionKey, me.Server.Version);
        return null;
    });

    /// <summary>Remembers the menu, so that the next start shows the same one before the server answers, or without it.</summary>
    public void SetMenu(MenuDto menu) => Change(_ =>
    {
        Write(_connection, MenuKey, JsonSerializer.Serialize(menu, ShellJson.Default.MenuDto));
        return null;
    });

    /// <summary>Remembers the value lists, the categories and the fields of the company, so that a form can be read without the server.</summary>
    public void SetLookups(LookupData lookups) => Change(_ =>
    {
        Write(_connection, LookupsKey, JsonSerializer.Serialize(lookups, LookupJson.Default.LookupData));
        return null;
    });

    // ---------------------------------------------------------------------------------------------------------------- one record

    /// <summary>Takes a record the server answered to this computer (a change, a conflict, a missing one). False when a newer one is there, or it was deleted here meanwhile.</summary>
    public bool Take(string module, string type, Guid id, long revision, string json, bool isOwnChange) => Change(edits =>
    {
        var isGone = !isOwnChange && _own.TryGetValue((type, id), out var own) && own.IsDeleted && revision <= own.Revision;
        if (!isGone && Put(module, type, id, revision, json, Text(AppClock.UtcNow)))
        {
            edits.Add(new CacheEdit(type, id, json));
        }

        return () =>
        {
            if (isOwnChange)
            {
                _own[(type, id)] = new OwnChange(revision, IsDeleted: false, ++_moment);
            }
        };
    }).Count > 0;

    /// <summary>Takes many records the server sent beside the stream in one transaction (the rows of a list). Returns those that are different now.</summary>
    public IReadOnlyList<CacheEdit> TakeAll(IEnumerable<StoredRecord> records) => Change(edits =>
    {
        foreach (var record in records)
        {
            var isGone = _own.TryGetValue((record.Type, record.Id), out var own) && own.IsDeleted && record.Revision <= own.Revision;
            if (!isGone && Put(record.Module, record.Type, record.Id, record.Revision, record.Json, Text(AppClock.UtcNow)))
            {
                edits.Add(new CacheEdit(record.Type, record.Id, record.Json));
            }
        }

        return null;
    });

    /// <summary>The records of a kind whose newest state is still to be looked at, with what was noted about them before.</summary>
    public IReadOnlyList<NamedRecord> Named(string type) =>
        Query("SELECT Id, Revision, Json FROM Record WHERE Type = $type AND IsMissing = 1",
            reader => new NamedRecord(Guid.Parse(reader.GetString(0)), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetString(2)), ("$type", type));

    /// <summary>Removes a record this computer deleted at the server, or one its module does not know any more.</summary>
    public bool Remove(string module, string type, Guid id, long revision) => Change(edits =>
    {
        if (Run("DELETE FROM Record WHERE Module = $module AND Type = $type AND Id = $id AND Revision <= $revision",
                ("$module", module), ("$type", type), ("$id", Text(id)), ("$revision", revision)) > 0)
        {
            edits.Add(new CacheEdit(type, id, null));
        }

        return () => _own[(type, id)] = new OwnChange(revision, IsDeleted: true, ++_moment);
    }).Count > 0;

    /// <summary>The state in which a record is here; null when it is not.</summary>
    public long? RevisionOf(string type, Guid id) =>
        Query("SELECT Revision FROM Record WHERE Type = $type AND Id = $id", reader => reader.GetInt64(0), ("$type", type), ("$id", Text(id))) is [var revision, ..] ? revision : null;

    /// <summary>Every record of a kind.</summary>
    public IReadOnlyList<CacheEdit> All(string type) =>
        Query("SELECT Id, Json FROM Record WHERE Type = $type AND Json IS NOT NULL", reader => new CacheEdit(type, Guid.Parse(reader.GetString(0)), reader.GetString(1)), ("$type", type));

    /// <summary>The records of these kinds whose newest state is still to be fetched.</summary>
    public IReadOnlyList<MissingRecord> Missing(IReadOnlySet<string> types) =>
    [
        .. Query("SELECT Module, Type, Id, Revision FROM Record WHERE IsMissing = 1",
            reader => new MissingRecord(reader.GetString(0), reader.GetString(1), Guid.Parse(reader.GetString(2)), reader.GetInt64(3))).Where(missing => types.Contains(missing.Type)),
    ];

    /// <summary>How many records there are, those this client does not know included (tests).</summary>
    internal long Count => Query("SELECT COUNT(*) FROM Record", reader => reader.GetInt64(0)) is [var count] ? count : 0;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_isClosed)
            {
                return;
            }

            _isClosed = true;
            _connection.Dispose();
        }

        if (_path is not null)
        {
            lock (InUse)
            {
                InUse.Remove(_path);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- SQL

    /// <summary>
    /// One change in one transaction: all of it or nothing. <paramref name="change"/> returns what is true once it is stored. After <see cref="Dispose"/> nothing happens: the answer was for a
    /// company nobody works in any more, the server still has it.
    /// </summary>
    private List<CacheEdit> Change(Func<List<CacheEdit>, Action?> change)
    {
        lock (_gate)
        {
            var edits = new List<CacheEdit>();
            if (_isClosed)
            {
                return edits;
            }

            try
            {
                using var transaction = _connection.BeginTransaction();
                var stored = change(edits);
                transaction.Commit();
                stored?.Invoke();
                return edits;
            }
            catch (SqliteException exception)
            {
                throw new CacheStoreException(exception);
            }
        }
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] values)
    {
        lock (_gate)
        {
            var found = new List<T>();
            if (_isClosed)
            {
                return found;
            }

            try
            {
                using var command = NewCommand(_connection, sql, values);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    found.Add(read(reader));
                }

                return found;
            }
            catch (SqliteException exception)
            {
                throw new CacheStoreException(exception);
            }
        }
    }

    /// <summary>
    /// Writes a record unless there is a newer one. Without JSON (a kind the server does not send) the older content stays, and the record waits to be fetched.
    /// </summary>
    private bool Put(string module, string type, Guid id, long revision, string? json, string changedAt) => Run(
        json is not null
            ? """
              INSERT INTO Record (Module, Type, Id, Revision, Json, IsMissing, ChangedAt) VALUES ($module, $type, $id, $revision, $json, 0, $changedAt)
              ON CONFLICT (Module, Type, Id) DO UPDATE SET Revision = excluded.Revision, Json = excluded.Json, IsMissing = 0, ChangedAt = excluded.ChangedAt
                WHERE excluded.Revision >= Record.Revision
              """
            : """
              INSERT INTO Record (Module, Type, Id, Revision, Json, IsMissing, ChangedAt) VALUES ($module, $type, $id, $revision, NULL, 1, $changedAt)
              ON CONFLICT (Module, Type, Id) DO UPDATE SET Revision = excluded.Revision, IsMissing = 1, ChangedAt = excluded.ChangedAt
                WHERE excluded.Revision > Record.Revision
              """,
        ("$module", module), ("$type", type), ("$id", Text(id)), ("$revision", revision), ("$json", (object?)json ?? DBNull.Value), ("$changedAt", changedAt)) > 0;

    private Row? ReadRow(string type, Guid id)
    {
        using var command = NewCommand(_connection, "SELECT Module, Revision, Json, ChangedAt FROM Record WHERE Type = $type AND Id = $id AND Json IS NOT NULL", ("$type", type), ("$id", Text(id)));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new Row(reader.GetString(0), type, id, reader.GetInt64(1), reader.GetString(2), reader.GetString(3)) : null;
    }

    private int Run(string sql, params (string Name, object Value)[] values)
    {
        using var command = NewCommand(_connection, sql, values);
        return command.ExecuteNonQuery();
    }

    private static string? Read(SqliteConnection connection, string key)
    {
        using var command = NewCommand(connection, "SELECT Value FROM State WHERE Key = $key", ("$key", key));
        return command.ExecuteScalar() as string;
    }

    private static void Write(SqliteConnection connection, string key, string value)
    {
        using var command = NewCommand(connection, "INSERT INTO State (Key, Value) VALUES ($key, $value) ON CONFLICT (Key) DO UPDATE SET Value = excluded.Value", ("$key", key), ("$value", value));
        command.ExecuteNonQuery();
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = NewCommand(connection, sql);
        command.ExecuteNonQuery();
    }

    private static SqliteCommand NewCommand(SqliteConnection connection, string sql, params (string Name, object Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static string Text(Guid id) => id.ToString("D");

    private static string Text(DateTimeOffset moment) => moment.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private sealed record Row(string Module, string Type, Guid Id, long Revision, string Json, string ChangedAt);

    /// <summary>What this computer changed itself since the cache is open: an answer asked for before it (<see cref="Moment"/>) does not know it.</summary>
    private sealed record OwnChange(long Revision, bool IsDeleted, long Moment);
}
