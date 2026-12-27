using System.Globalization;
using MatBiz.Core.Business;
using Microsoft.Data.Sqlite;

namespace MatBiz.Core.Infrastructure;

/// <summary>How far a file of the incoming folder is.</summary>
internal enum InboxStep
{
    /// <summary>Nothing is on its way: it was never sent, or everything about it is done.</summary>
    None = 0,

    /// <summary>It was sent, and nobody knows yet how that ended.</summary>
    Sent = 1,

    /// <summary>The server has it; it only has to be put away.</summary>
    Taken = 2,

    /// <summary>The server does not want it; it only has to be put away.</summary>
    Refused = 3,
}

/// <summary>A file by its content. The same content is the same file, whatever its name.</summary>
/// <param name="Hash">The SHA-256 of the content.</param>
/// <param name="Step">How far it is.</param>
/// <param name="Name">The name it was sent with: sent again, everything about the call has to be the same.</param>
/// <param name="Round">Counts how often it was through: put into the folder once more later, it is a new call.</param>
/// <param name="Reason">Why the server refused it.</param>
internal sealed record InboxEntry(string Hash, InboxStep Step, string Name, int Round, string? Reason = null)
{
    /// <summary>The <c>Idempotency-Key</c> of the call.</summary>
    public string Key => Round == 0 ? Hash : $"{Hash}-{Round.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>
/// What became of the files of the incoming folder (tables <c>InboxFile</c> and <c>InboxRun</c> in matbiz.db), written before a file is sent and again when the answer is there: a program that ends in
/// the middle knows at its next start where it was.
/// </summary>
internal static class InboxStore
{
    /// <summary>A file that is through is forgotten after so long: the server knows it by then itself.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromDays(60);

    internal static void Prepare(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS InboxFile (
              ConnectionId TEXT NOT NULL,
              CompanyId TEXT NOT NULL,
              Hash TEXT NOT NULL,
              Step INTEGER NOT NULL,
              Name TEXT NOT NULL,
              Round INTEGER NOT NULL,
              Reason TEXT NULL,
              ChangedAt TEXT NOT NULL,
              PRIMARY KEY (ConnectionId, CompanyId, Hash));
            CREATE TABLE IF NOT EXISTS InboxRun (
              ConnectionId TEXT NOT NULL,
              CompanyId TEXT NOT NULL,
              LastRun TEXT NOT NULL,
              PRIMARY KEY (ConnectionId, CompanyId))
            """;
        command.ExecuteNonQuery();
    }

    public static InboxEntry? Find(Guid connection, Guid company, string hash)
    {
        lock (Database.Gate)
        {
            using var command = Command("SELECT Hash, Step, Name, Round, Reason FROM InboxFile WHERE ConnectionId = $connection AND CompanyId = $company AND Hash = $hash", connection, company, ("$hash", hash));
            using var reader = command.ExecuteReader();
            return reader.Read() ? new InboxEntry(reader.GetString(0), (InboxStep)reader.GetInt32(1), reader.GetString(2), reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4)) : null;
        }
    }

    public static void Save(Guid connection, Guid company, InboxEntry entry)
    {
        lock (Database.Gate)
        {
            using var command = Command(
                """
                INSERT INTO InboxFile (ConnectionId, CompanyId, Hash, Step, Name, Round, Reason, ChangedAt) VALUES ($connection, $company, $hash, $step, $name, $round, $reason, $now)
                ON CONFLICT (ConnectionId, CompanyId, Hash) DO UPDATE SET Step = excluded.Step, Name = excluded.Name, Round = excluded.Round, Reason = excluded.Reason, ChangedAt = excluded.ChangedAt
                """,
                connection, company, ("$hash", entry.Hash), ("$step", (int)entry.Step), ("$name", entry.Name), ("$round", entry.Round), ("$reason", (object?)entry.Reason ?? DBNull.Value), ("$now", Text(AppClock.UtcNow)));
            command.ExecuteNonQuery();
            using var old = Command("DELETE FROM InboxFile WHERE ConnectionId = $connection AND CompanyId = $company AND Step = 0 AND ChangedAt < $old", connection, company, ("$old", Text(AppClock.UtcNow - Kept)));
            old.ExecuteNonQuery();
        }
    }

    public static DateTimeOffset? LastRun(Guid connection, Guid company)
    {
        lock (Database.Gate)
        {
            using var command = Command("SELECT LastRun FROM InboxRun WHERE ConnectionId = $connection AND CompanyId = $company", connection, company);
            return command.ExecuteScalar() is string text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : null;
        }
    }

    public static void SaveRun(Guid connection, Guid company, DateTimeOffset time)
    {
        lock (Database.Gate)
        {
            using var command = Command("INSERT INTO InboxRun (ConnectionId, CompanyId, LastRun) VALUES ($connection, $company, $time) ON CONFLICT (ConnectionId, CompanyId) DO UPDATE SET LastRun = excluded.LastRun",
                connection, company, ("$time", Text(time)));
            command.ExecuteNonQuery();
        }
    }

    private static string Text(DateTimeOffset time) => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static SqliteCommand Command(string sql, Guid connection, Guid company, params ReadOnlySpan<(string Name, object Value)> values)
    {
        var command = Database.Connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$connection", connection.ToString("D"));
        command.Parameters.AddWithValue("$company", company.ToString("D"));
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}
