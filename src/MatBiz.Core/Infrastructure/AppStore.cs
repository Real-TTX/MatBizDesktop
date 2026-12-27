using System.Globalization;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using Microsoft.Data.Sqlite;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// The connections of this computer (table <c>Connection</c> in matbiz.db, <see cref="Database"/>). The column <c>ProtectedKey</c> holds what <see cref="DeviceKeys"/> gives for the row, never
/// the key itself, and leaves this class only through <see cref="ProtectedKeyOf"/>. A change that comes from an answer of the server names the sign-in it asked with (<c>KeyId</c>): the answer
/// to an older key changes nothing.
/// </summary>
internal static class AppStore
{
    private const string Columns = "Id, Kind, ServerUrl, ServerName, AccountName, AccountId, CompanyId, CompanyName, State, CheckedAt, IsOpen, KeyId";

    /// <summary>Makes the table in a new database.</summary>
    internal static void Prepare(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Connection (
              Id TEXT NOT NULL PRIMARY KEY,
              Kind INTEGER NOT NULL,
              ServerUrl TEXT NOT NULL,
              ServerName TEXT NOT NULL,
              AccountName TEXT NOT NULL,
              AccountId TEXT NULL,
              CompanyId TEXT NULL,
              CompanyName TEXT NOT NULL,
              State INTEGER NOT NULL,
              CheckedAt TEXT NULL,
              IsOpen INTEGER NOT NULL,
              KeyId TEXT NOT NULL,
              ProtectedKey TEXT NOT NULL,
              CreatedAt TEXT NOT NULL,
              ChangedAt TEXT NOT NULL)
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>Every connection, the oldest first.</summary>
    public static IReadOnlyList<Connection> List() => Read($"SELECT {Columns} FROM Connection ORDER BY rowid");

    public static Connection? Find(Guid id) => Read($"SELECT {Columns} FROM Connection WHERE Id = $id", ("$id", Text(id))).FirstOrDefault();

    /// <summary>What <see cref="DeviceKeys"/> needs to read the key of a connection; null when the connection is gone.</summary>
    public static string? ProtectedKeyOf(Connection connection)
    {
        lock (Database.Gate)
        {
            using var command = Command("SELECT ProtectedKey FROM Connection WHERE Id = $id AND KeyId = $keyId", ("$id", Text(connection.Id)), ("$keyId", Text(connection.KeyId)));
            return command.ExecuteScalar() as string;
        }
    }

    /// <summary>Stores a connection after a sign-in, new or in place of the one with its id, and removes the ones it replaces. All of it or nothing.</summary>
    public static void Save(Connection connection, string protectedKey, IEnumerable<Guid>? replaced = null)
    {
        lock (Database.Gate)
        {
            using var transaction = Database.Connection.BeginTransaction();
            foreach (var id in replaced ?? [])
            {
                Execute("DELETE FROM Connection WHERE Id = $id", ("$id", Text(id)));
            }

            Execute(
                $"""
                INSERT INTO Connection ({Columns}, ProtectedKey, CreatedAt, ChangedAt)
                VALUES ($id, $kind, $serverUrl, $serverName, $accountName, $accountId, $companyId, $companyName, $state, $checkedAt, $isOpen, $keyId, $protectedKey, $now, $now)
                ON CONFLICT (Id) DO UPDATE SET Kind = excluded.Kind, ServerUrl = excluded.ServerUrl, ServerName = excluded.ServerName, AccountName = excluded.AccountName,
                  AccountId = excluded.AccountId, CompanyId = excluded.CompanyId, CompanyName = excluded.CompanyName, State = excluded.State, CheckedAt = excluded.CheckedAt,
                  IsOpen = excluded.IsOpen, KeyId = excluded.KeyId, ProtectedKey = excluded.ProtectedKey, ChangedAt = excluded.ChangedAt
                """,
                ("$id", Text(connection.Id)),
                ("$kind", (int)connection.Kind),
                ("$serverUrl", connection.ServerUrl),
                ("$serverName", connection.ServerName),
                ("$accountName", connection.AccountName),
                ("$accountId", Text(connection.AccountId)),
                ("$companyId", Text(connection.CompanyId)),
                ("$companyName", connection.CompanyName),
                ("$state", (int)connection.State),
                ("$checkedAt", Text(connection.CheckedAt)),
                ("$isOpen", connection.IsOpen ? 1 : 0),
                ("$keyId", Text(connection.KeyId)),
                ("$protectedKey", protectedKey),
                ("$now", Text(AppClock.UtcNow)));
            if (connection.IsOpen)
            {
                SetOpen(connection.Id);
            }

            transaction.Commit();
        }
    }

    /// <summary>What the server said to a check. False when the connection is gone or has another key by now.</summary>
    public static bool SetChecked(Guid id, Guid keyId, string serverName, string accountName) => Execute(
        "UPDATE Connection SET State = $state, CheckedAt = $now, ServerName = $serverName, AccountName = $accountName, ChangedAt = $now WHERE Id = $id AND KeyId = $keyId",
        ("$state", (int)ConnectionState.Connected),
        ("$now", Text(AppClock.UtcNow)),
        ("$serverName", serverName),
        ("$accountName", accountName),
        ("$id", Text(id)),
        ("$keyId", Text(keyId))) > 0;

    public static bool SetState(Guid id, Guid keyId, ConnectionState state) => Execute(
        "UPDATE Connection SET State = $state, ChangedAt = $now WHERE Id = $id AND KeyId = $keyId AND State <> $state",
        ("$state", (int)state),
        ("$now", Text(AppClock.UtcNow)),
        ("$id", Text(id)),
        ("$keyId", Text(keyId))) > 0;

    public static bool SetCompany(Guid id, Guid keyId, Guid? companyId, string companyName) => Execute(
        "UPDATE Connection SET CompanyId = $companyId, CompanyName = $companyName, ChangedAt = $now WHERE Id = $id AND KeyId = $keyId",
        ("$companyId", Text(companyId)),
        ("$companyName", companyName),
        ("$now", Text(AppClock.UtcNow)),
        ("$id", Text(id)),
        ("$keyId", Text(keyId))) > 0;

    /// <summary>Makes this connection the open one, and only this one. False (and nothing changed) when it is gone.</summary>
    public static bool SetOpen(Guid id) => Execute(
        "UPDATE Connection SET IsOpen = (Id = $id) WHERE EXISTS (SELECT 1 FROM Connection WHERE Id = $id)", ("$id", Text(id))) > 0;

    public static void Delete(Guid id) => Execute("DELETE FROM Connection WHERE Id = $id", ("$id", Text(id)));

    private static List<Connection> Read(string sql, params (string Name, object Value)[] values)
    {
        lock (Database.Gate)
        {
            using var command = Command(sql, values);
            using var reader = command.ExecuteReader();
            var found = new List<Connection>();
            while (reader.Read())
            {
                found.Add(new Connection
                {
                    Id = Guid.Parse(reader.GetString(0)),
                    Kind = (ConnectionKind)reader.GetInt32(1),
                    ServerUrl = reader.GetString(2),
                    ServerName = reader.GetString(3),
                    AccountName = reader.GetString(4),
                    AccountId = reader.IsDBNull(5) ? null : Guid.Parse(reader.GetString(5)),
                    CompanyId = reader.IsDBNull(6) ? null : Guid.Parse(reader.GetString(6)),
                    CompanyName = reader.GetString(7),
                    State = (ConnectionState)reader.GetInt32(8),
                    CheckedAt = reader.IsDBNull(9) ? null : DateTimeOffset.Parse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    IsOpen = reader.GetInt32(10) != 0,
                    KeyId = Guid.Parse(reader.GetString(11)),
                });
            }

            return found;
        }
    }

    internal static int Execute(string sql, params (string Name, object Value)[] values)
    {
        lock (Database.Gate)
        {
            using var command = Command(sql, values);
            return command.ExecuteNonQuery();
        }
    }

    internal static SqliteCommand Command(string sql, params (string Name, object Value)[] values)
    {
        var command = Database.Connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    internal static object Text(Guid? id) => id is { } value ? value.ToString("D") : DBNull.Value;

    internal static object Text(DateTimeOffset? moment) => moment is { } value ? value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : DBNull.Value;
}
