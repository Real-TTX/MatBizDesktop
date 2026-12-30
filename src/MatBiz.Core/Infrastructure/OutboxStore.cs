using System.Collections.Concurrent;
using System.Globalization;
using MatBiz.Core.Models;
using Microsoft.Data.Sqlite;

namespace MatBiz.Core.Infrastructure;

/// <summary>Why the waiting drafts of a company cannot be read.</summary>
internal enum OutboxTrouble
{
    None = 0,

    /// <summary>A newer MatBiz wrote the file. It stays as it is.</summary>
    Newer = 1,

    /// <summary>The disk or a lock: the next look tries it again.</summary>
    Unreadable = 2,
}

/// <summary>The waiting drafts of a company, the oldest first.</summary>
internal sealed record OutboxContent(IReadOnlyList<OutboxEntry> Entries, OutboxTrouble Trouble = OutboxTrouble.None);

/// <summary>The file did not take a change; nothing of it is stored.</summary>
internal sealed class OutboxStoreException(string reason, Exception? inner = null) : Exception(reason, inner);

/// <summary>
/// The files of the <see cref="Business.Outbox"/>: <c>outbox/&lt;connection&gt;/&lt;company&gt;.db</c>, beside the cache and never in it. What stands in them exists nowhere else, so nothing here
/// deletes one by itself: a damaged file is set aside, one of a newer version left alone, and only <see cref="DeleteAll"/> (after the person said yes) removes them. Every change is one transaction
/// that is on the disk when it returns. A file is open only while it is read or written; what it holds is kept in memory. No key, no password is ever in it.
/// </summary>
internal static class OutboxStore
{
    /// <summary>The version of the tables. A file with a higher one is not touched.</summary>
    internal const int Schema = 1;

    private const string Aside = ".aside-";
    private const string Deleted = ".deleted";

    /// <summary>A file that could not be read is not tried at every glance of a page.</summary>
    private static readonly TimeSpan TryAgain = TimeSpan.FromSeconds(3);

    /// <summary>Whoever writes holds it, for as long as the disk takes. Who only looks does not wait for it: the pages look all the time.</summary>
    private static readonly Lock Gate = new();
    private static readonly ConcurrentDictionary<string, (OutboxContent Content, long Until)> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tests: called before a change is written, while everybody else who writes waits.</summary>
    internal static Action? Writing { get; set; }

    internal static string FolderOf(Guid connection) => Path.Combine(AppPaths.OutboxDirectory, connection.ToString("D"));

    internal static string FileOf(CacheOwner owner) => Path.Combine(FolderOf(owner.ConnectionId), owner.CompanyId.ToString("D") + ".db");

    /// <summary>What waits in a company. Never fails: <see cref="OutboxContent.Trouble"/> says when it cannot be read.</summary>
    public static OutboxContent Read(CacheOwner owner)
    {
        if (Known.TryGetValue(FileOf(owner), out var known) && Environment.TickCount64 < known.Until)
        {
            return known.Content;
        }

        lock (Gate)
        {
            return ReadKnown(owner);
        }
    }

    /// <summary>
    /// One change: <paramref name="change"/> gets what waits now and says what waits from now on. It runs alone, so whoever looks at an entry in it can rely on what it sees. What it throws goes
    /// to the caller, and nothing is stored.
    /// </summary>
    /// <exception cref="OutboxStoreException">The file did not take it.</exception>
    public static T Change<T>(CacheOwner owner, Func<IReadOnlyList<OutboxEntry>, (IReadOnlyList<OutboxEntry> Now, T Result)> change)
    {
        lock (Gate)
        {
            var before = ReadKnown(owner);
            if (before.Trouble != OutboxTrouble.None)
            {
                throw new OutboxStoreException(before.Trouble.ToString());
            }

            var (now, result) = change(before.Entries);
            if (!ReferenceEquals(now, before.Entries))
            {
                if (!IsSample(owner))
                {
                    Store(owner, before.Entries, now);
                }

                Known[FileOf(owner)] = (new OutboxContent([.. now]), long.MaxValue);
            }

            return result;
        }
    }

    /// <summary>How many drafts wait in all companies of a connection. <c>IsUnclear</c>: there are files nobody here can read, with drafts in them.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="which">Only these companies; null: all.</param>
    public static (int Count, bool IsUnclear) CountOf(Guid connection, Func<Guid, bool>? which = null)
    {
        lock (Gate)
        {
            var (count, isUnclear) = (0, false);
            if (!FinishDeleting(FolderOf(connection)))
            {
                return (0, false); // the person gave them up, only the disk has not
            }

            foreach (var path in FilesOf(connection, which))
            {
                if (Known.TryGetValue(path, out var known) && known.Content.Trouble == OutboxTrouble.None)
                {
                    count += known.Content.Entries.Count;
                    continue;
                }

                try
                {
                    using var file = NewConnection(path, SqliteOpenMode.ReadWrite);
                    file.Open();
                    count += Convert.ToInt32(Scalar(file, "SELECT COUNT(*) FROM OutboxEntry") ?? 0, CultureInfo.InvariantCulture);
                }
                catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
                {
                    isUnclear = true;
                }
            }

            return (count, isUnclear || SetAside(connection).Count > 0);
        }
    }

    /// <summary>The damaged files of a connection that were set aside.</summary>
    public static IReadOnlyList<string> SetAside(Guid connection) => [.. FilesIn(FolderOf(connection), "*" + Aside + "*").Where(file => !file.EndsWith("-journal", StringComparison.Ordinal))];

    /// <summary>Deletes the waiting drafts of some companies of a connection: the person said yes. False: a file is held by something else and stays.</summary>
    public static bool Delete(Guid connection, Func<Guid, bool> which)
    {
        lock (Gate)
        {
            var isDone = true;
            foreach (var path in FilesOf(connection, which))
            {
                Known.TryRemove(path, out _);
                isDone &= TryDelete(path);
                TryDelete(path + "-journal");
            }

            return isDone;
        }
    }

    /// <summary>Deletes the waiting drafts of a connection, all of them: the person said yes, or gave the connection to another account.</summary>
    public static void DeleteAll(Guid connection)
    {
        lock (Gate)
        {
            var folder = FolderOf(connection);
            Forget(folder);
            if (!Directory.Exists(folder))
            {
                return;
            }

            // another name first: a file somebody holds would leave the folder in place, and the same connection could read it again
            var gone = $"{folder}-{Guid.NewGuid():N}{Deleted}";
            try
            {
                Directory.Move(folder, gone);
                FinishDeleting(folder); // the mark of an earlier try
                Directory.Delete(gone, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Waiting drafts could not be deleted: {exception.GetType().Name}");
                if (Directory.Exists(folder))
                {
                    Mark(folder); // the next look or the next start goes on
                    foreach (var file in FilesIn(folder, "*"))
                    {
                        TryDelete(file);
                    }

                    FinishDeleting(folder);
                }
            }
        }
    }

    /// <summary>The same account has another connection from now on: its drafts go with it. A company both have keeps the drafts of the new one, the other file is set aside.</summary>
    public static void Move(Guid from, Guid to)
    {
        lock (Gate)
        {
            var (source, target) = (FolderOf(from), FolderOf(to));
            Forget(source);
            Forget(target);
            if (!FinishDeleting(source) || !FinishDeleting(target))
            {
                return;
            }

            try
            {
                foreach (var file in FilesIn(source, "*"))
                {
                    Directory.CreateDirectory(target);
                    var there = Path.Combine(target, Path.GetFileName(file));
                    File.Move(file, File.Exists(there) ? NameAside(there) : there);
                }

                if (Directory.Exists(source))
                {
                    Directory.Delete(source, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Waiting drafts could not be moved: {exception.GetType().Name}");
            }
        }
    }

    /// <summary>Finishes what <see cref="DeleteAll"/> began before the program ended.</summary>
    public static void DeleteLeftOver()
    {
        lock (Gate)
        {
            try
            {
                if (Directory.Exists(AppPaths.OutboxDirectory))
                {
                    foreach (var folder in Directory.EnumerateDirectories(AppPaths.OutboxDirectory, "*" + Deleted).ToList())
                    {
                        Directory.Delete(folder, recursive: true);
                    }

                    foreach (var mark in FilesIn(AppPaths.OutboxDirectory, "*" + Deleted))
                    {
                        FinishDeleting(mark[..^Deleted.Length]);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Old waiting drafts could not be deleted: {exception.GetType().Name}");
            }
        }
    }

    /// <summary>The files are read again: the program starts anew (tests).</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            Known.Clear();
            Writing = null;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- one file

    /// <summary>The company of the pictures has no server and no files.</summary>
    private static bool IsSample(CacheOwner owner) => owner.Server.Length == 0;

    private static OutboxContent ReadKnown(CacheOwner owner)
    {
        var path = FileOf(owner);
        if (Known.TryGetValue(path, out var known) && Environment.TickCount64 < known.Until)
        {
            return known.Content;
        }

        var content = IsSample(owner) ? new OutboxContent([]) : ReadFile(path, owner);
        Known[path] = (content, content.Trouble == OutboxTrouble.Unreadable ? Environment.TickCount64 + (long)TryAgain.TotalMilliseconds : long.MaxValue);
        return content;
    }

    private static OutboxContent ReadFile(string path, CacheOwner owner)
    {
        if (!FinishDeleting(Path.GetDirectoryName(path)!))
        {
            return new OutboxContent([], OutboxTrouble.Unreadable); // nothing new comes beside what still has to go
        }

        if (!File.Exists(path))
        {
            return new OutboxContent([]);
        }

        try
        {
            using (var file = NewConnection(path, SqliteOpenMode.ReadWrite))
            {
                file.Open();
                Execute(file, "PRAGMA busy_timeout = 2000");
                if (Convert.ToInt64(Scalar(file, "SELECT COUNT(*) FROM sqlite_master") ?? 0, CultureInfo.InvariantCulture) == 0)
                {
                    return new OutboxContent([]); // the program ended before anything was in it
                }

                if (!int.TryParse(ReadState(file, "schema"), CultureInfo.InvariantCulture, out var schema))
                {
                    throw new FormatException("no version");
                }

                if (schema > Schema)
                {
                    Log.Warning("The waiting drafts are of a newer version");
                    return new OutboxContent([], OutboxTrouble.Newer);
                }

                if (IsOf(file, owner))
                {
                    return new OutboxContent(ReadEntries(file));
                }
            }

            Log.Warning("Waiting drafts of another account were set aside");
            PutAside(path);
            return new OutboxContent([]);
        }
        catch (Exception exception) when (exception is FormatException || (exception is SqliteException sqlite && CacheStore.IsDamage(sqlite)))
        {
            try
            {
                Log.Warning($"A damaged file of waiting drafts was set aside: {Reason(exception)}");
                PutAside(path);
                return new OutboxContent([]);
            }
            catch (Exception locked) when (locked is IOException or UnauthorizedAccessException)
            {
                return new OutboxContent([], OutboxTrouble.Unreadable);
            }
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The waiting drafts could not be read: {Reason(exception)}");
            return new OutboxContent([], OutboxTrouble.Unreadable);
        }
    }

    private static void Store(CacheOwner owner, IReadOnlyList<OutboxEntry> before, IReadOnlyList<OutboxEntry> now)
    {
        var path = FileOf(owner);
        Writing?.Invoke();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                Write(path, owner, before, now);
            }
            catch (SqliteException exception) when (CacheStore.IsDamage(exception))
            {
                Log.Warning($"A damaged file of waiting drafts was written anew: {Reason(exception)}");
                PutAside(path);
                Write(path, owner, [], now); // everything of it is in memory
            }
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The waiting drafts could not be stored: {Reason(exception)}");
            throw new OutboxStoreException(Reason(exception), exception);
        }
    }

    /// <summary>
    /// A power cut takes nothing the person was told is saved: the change is done when the journal is emptied, and that is on the disk before the call returns. macOS needs a word of its own for it, else
    /// the data may stay in the drive.
    /// </summary>
    internal static void Prepare(SqliteConnection file)
    {
        Execute(file, "PRAGMA busy_timeout = 5000");
        Execute(file, "PRAGMA journal_mode = TRUNCATE");
        Execute(file, "PRAGMA synchronous = FULL");
        Execute(file, "PRAGMA fullfsync = 1");
    }

    private static void Write(string path, CacheOwner owner, IReadOnlyList<OutboxEntry> before, IReadOnlyList<OutboxEntry> now)
    {
        using var file = NewConnection(path, SqliteOpenMode.ReadWriteCreate);
        file.Open();
        Prepare(file);
        using var transaction = file.BeginTransaction();
        Execute(file, "CREATE TABLE IF NOT EXISTS State (Key TEXT NOT NULL PRIMARY KEY, Value TEXT NOT NULL) WITHOUT ROWID");
        Execute(file, """
            CREATE TABLE IF NOT EXISTS OutboxEntry (
              Id TEXT NOT NULL PRIMARY KEY,
              Module TEXT NOT NULL,
              Kind TEXT NOT NULL,
              RecordId TEXT NOT NULL UNIQUE,
              Operation TEXT NOT NULL,
              BaseRevision INTEGER NOT NULL,
              Json TEXT NOT NULL,
              CreatedAt TEXT NOT NULL,
              ChangedAt TEXT NOT NULL,
              State TEXT NOT NULL,
              Attempts INTEGER NOT NULL,
              Error TEXT NULL,
              Field TEXT NULL,
              ServerJson TEXT NULL)
            """);
        foreach (var (key, value) in new[] { ("schema", Schema.ToString(CultureInfo.InvariantCulture)), ("account", AccountOf(owner)), ("server", owner.Server) })
        {
            Execute(file, "INSERT INTO State (Key, Value) VALUES ($key, $value) ON CONFLICT (Key) DO UPDATE SET Value = excluded.Value", ("$key", key), ("$value", value));
        }

        foreach (var gone in before.Where(entry => !now.Contains(entry)))
        {
            Execute(file, "DELETE FROM OutboxEntry WHERE Id = $id", ("$id", Text(gone.Id)));
        }

        foreach (var entry in now)
        {
            // what is there already stays untouched. It is written all the same: the file may be a new one, for the old one was damaged or is gone
            Execute(file, $"""
                INSERT {(before.Contains(entry) ? "OR IGNORE " : "")}INTO OutboxEntry (Id, Module, Kind, RecordId, Operation, BaseRevision, Json, CreatedAt, ChangedAt, State, Attempts, Error, Field, ServerJson)
                VALUES ($id, $module, $kind, $record, $operation, $base, $json, $created, $changed, $state, $attempts, $error, $field, $server)
                """,
                ("$id", Text(entry.Id)), ("$module", entry.Module), ("$kind", entry.Kind), ("$record", Text(entry.RecordId)), ("$operation", entry.Operation.ToString()), ("$base", entry.BaseRevision),
                ("$json", entry.Json), ("$created", Text(entry.CreatedAt)), ("$changed", Text(entry.ChangedAt)), ("$state", entry.State.ToString()), ("$attempts", entry.Attempts),
                ("$error", (object?)entry.Error ?? DBNull.Value), ("$field", (object?)entry.Field ?? DBNull.Value), ("$server", (object?)entry.ServerJson ?? DBNull.Value));
        }

        transaction.Commit();
    }

    private static List<OutboxEntry> ReadEntries(SqliteConnection file)
    {
        using var command = NewCommand(file,
            "SELECT Id, Module, Kind, RecordId, Operation, BaseRevision, Json, CreatedAt, ChangedAt, State, Attempts, Error, Field, ServerJson FROM OutboxEntry ORDER BY CreatedAt, rowid");
        using var reader = command.ExecuteReader();
        var entries = new List<OutboxEntry>();
        while (reader.Read())
        {
            string? Maybe(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
            entries.Add(new OutboxEntry
            {
                Id = Guid.Parse(reader.GetString(0)), Module = reader.GetString(1), Kind = reader.GetString(2), RecordId = Guid.Parse(reader.GetString(3)),
                Operation = Word<OutboxOperation>(reader.GetString(4)), BaseRevision = reader.GetInt64(5), Json = reader.GetString(6), CreatedAt = Moment(reader.GetString(7)),
                ChangedAt = Moment(reader.GetString(8)), State = Word<OutboxState>(reader.GetString(9)), Attempts = reader.GetInt32(10), Error = Maybe(11), Field = Maybe(12), ServerJson = Maybe(13),
            });
        }

        return entries;

        static T Word<T>(string text)
            where T : struct, Enum => Enum.TryParse<T>(text, out var word) && Enum.IsDefined(word) ? word : throw new FormatException($"no {typeof(T).Name}");
    }

    private static bool IsOf(SqliteConnection file, CacheOwner owner) => ReadState(file, "account") == AccountOf(owner) && ReadState(file, "server") == owner.Server;

    private static string AccountOf(CacheOwner owner) => owner.AccountId?.ToString("D") ?? "";

    private static string? ReadState(SqliteConnection file, string key) => Scalar(file, "SELECT Value FROM State WHERE Key = $key", ("$key", key)) as string;

    // ---------------------------------------------------------------------------------------------------------------- files

    private static void PutAside(string path)
    {
        var aside = NameAside(path);
        foreach (var end in new[] { "", "-journal", "-wal", "-shm" }.Where(end => File.Exists(path + end)))
        {
            if (end.Length > 0 && new FileInfo(path + end).Length == 0)
            {
                File.Delete(path + end); // the emptied journal of a change that is done
            }
            else
            {
                File.Move(path + end, aside + end);
            }
        }
    }

    private static string NameAside(string path) =>
        $"{path}{Aside}{AppClock.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{Guid.NewGuid().ToString("N")[..6]}";

    private static List<string> FilesIn(string folder, string pattern)
    {
        try
        {
            return Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder, pattern)] : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> FilesOf(Guid connection, Func<Guid, bool>? which) =>
        FilesIn(FolderOf(connection), "*.db").Where(path => which is null || (Guid.TryParse(Path.GetFileNameWithoutExtension(path), out var company) && which(company)));

    /// <summary>Everything in the folder has to go, but something holds it. The mark is a file beside the folder with its name.</summary>
    private static void Mark(string folder)
    {
        try
        {
            File.WriteAllText(folder + Deleted, "");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Waiting drafts to be deleted could not be marked: {exception.GetType().Name}");
        }
    }

    /// <summary>Deletes a folder with a <see cref="Mark"/>, and then the mark. False: something still holds it. Without a mark there is nothing to do.</summary>
    private static bool FinishDeleting(string folder)
    {
        try
        {
            if (File.Exists(folder + Deleted))
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }

                File.Delete(folder + Deleted);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Forget(string folder)
    {
        foreach (var path in Known.Keys.Where(path => path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            Known.TryRemove(path, out _);
        }
    }

    private static bool TryDelete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"A file of waiting drafts could not be deleted: {exception.GetType().Name}");
            return false;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- SQL

    private static SqliteConnection NewConnection(string path, SqliteOpenMode mode) => new(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());

    private static object? Scalar(SqliteConnection file, string sql, params (string Name, object Value)[] values)
    {
        using var command = NewCommand(file, sql, values);
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection file, string sql, params (string Name, object Value)[] values)
    {
        using var command = NewCommand(file, sql, values);
        command.ExecuteNonQuery();
    }

    private static SqliteCommand NewCommand(SqliteConnection file, string sql, params (string Name, object Value)[] values)
    {
        var command = file.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static string Text(Guid id) => id.ToString("D");

    private static string Text(DateTimeOffset moment) => moment.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Moment(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static string Reason(Exception exception) => exception is SqliteException sqlite ? $"SQLite {sqlite.SqliteErrorCode}" : exception.GetType().Name;
}
