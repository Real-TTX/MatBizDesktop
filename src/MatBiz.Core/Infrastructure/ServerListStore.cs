using System.Globalization;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using Microsoft.Data.Sqlite;

namespace MatBiz.Core.Infrastructure;

/// <summary>A connection of this computer as the list in MatCloud has it, or is to have it.</summary>
/// <param name="Id">The connection.</param>
/// <param name="Entry">What stands there.</param>
/// <param name="ChangedAt">When it changed here: the newer change wins in MatCloud.</param>
/// <param name="IsDeleted">The connection is gone here, so the entry goes there.</param>
/// <param name="IsPending">MatCloud does not have it yet.</param>
internal sealed record OwnServer(Guid Id, ServerEntry Entry, DateTimeOffset ChangedAt, bool IsDeleted, bool IsPending);

/// <summary>
/// The list of servers in MatCloud (table <c>CloudServer</c> in matbiz.db): the connections of this computer with what MatCloud still has to hear of them, and the servers of the other computers as
/// of the last sync. It is empty while nobody is signed in at MatCloud. Whoever reads and writes in one go holds <see cref="Database.Gate"/>.
/// </summary>
internal static class ServerListStore
{
    internal static void Prepare(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS CloudServer (
              Id TEXT NOT NULL PRIMARY KEY,
              IsOwn INTEGER NOT NULL,
              ServerUrl TEXT NOT NULL,
              ServerName TEXT NOT NULL,
              CompanyId TEXT NULL,
              CompanyName TEXT NOT NULL,
              ChangedAt TEXT NOT NULL,
              IsDeleted INTEGER NOT NULL,
              IsPending INTEGER NOT NULL)
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>The connections of this computer, also the ones whose end MatCloud does not know yet.</summary>
    public static IReadOnlyList<OwnServer> Own() => Read("IsOwn = 1", reader => new OwnServer(
        Guid.Parse(reader.GetString(0)), new ServerEntry(reader.GetString(1), reader.GetString(2), CompanyOf(reader), reader.GetString(4)),
        DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), reader.GetInt32(6) != 0, reader.GetInt32(7) != 0));

    /// <summary>The servers of the other computers, the ones changed last first.</summary>
    public static IReadOnlyList<OfferedServer> Others() => Read("IsOwn = 0", reader =>
        new OfferedServer(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), CompanyOf(reader), reader.GetString(4)));

    public static void SaveOwn(OwnServer server) => Save(server.Id, isOwn: true, server.Entry, server.ChangedAt, server.IsDeleted, server.IsPending);

    /// <summary>The servers of the other computers are these and no others.</summary>
    public static void ReplaceOthers(IEnumerable<(OfferedServer Server, DateTimeOffset ChangedAt)> servers)
    {
        lock (Database.Gate)
        {
            using var transaction = Database.Connection.BeginTransaction();
            AppStore.Execute("DELETE FROM CloudServer WHERE IsOwn = 0");
            foreach (var (server, changedAt) in servers)
            {
                Save(server.Id, isOwn: false, new ServerEntry(server.ServerUrl, server.ServerName, server.CompanyId, server.CompanyName), changedAt, isDeleted: false, isPending: false);
            }

            transaction.Commit();
        }
    }

    /// <summary>Everything of this computer waits to be sent again, and what is known of the other computers goes.</summary>
    public static void SendOwnAgain() => AppStore.Execute("DELETE FROM CloudServer WHERE IsOwn = 0; UPDATE CloudServer SET IsPending = 1");

    public static void Delete(Guid id) => AppStore.Execute("DELETE FROM CloudServer WHERE Id = $id", ("$id", AppStore.Text(id)));

    public static void Clear() => AppStore.Execute("DELETE FROM CloudServer");

    private static void Save(Guid id, bool isOwn, ServerEntry entry, DateTimeOffset changedAt, bool isDeleted, bool isPending) => AppStore.Execute(
        """
        INSERT OR REPLACE INTO CloudServer (Id, IsOwn, ServerUrl, ServerName, CompanyId, CompanyName, ChangedAt, IsDeleted, IsPending)
        VALUES ($id, $isOwn, $serverUrl, $serverName, $companyId, $companyName, $changedAt, $isDeleted, $isPending)
        """,
        ("$id", AppStore.Text(id)),
        ("$isOwn", isOwn ? 1 : 0),
        ("$serverUrl", entry.ServerUrl ?? ""),
        ("$serverName", entry.ServerName ?? ""),
        ("$companyId", AppStore.Text(entry.CompanyId)),
        ("$companyName", entry.CompanyName ?? ""),
        ("$changedAt", AppStore.Text(changedAt)),
        ("$isDeleted", isDeleted ? 1 : 0),
        ("$isPending", isPending ? 1 : 0));

    private static Guid? CompanyOf(SqliteDataReader reader) => reader.IsDBNull(3) ? null : Guid.Parse(reader.GetString(3));

    private static List<T> Read<T>(string condition, Func<SqliteDataReader, T> row)
    {
        lock (Database.Gate)
        {
            using var command = AppStore.Command($"SELECT Id, ServerUrl, ServerName, CompanyId, CompanyName, ChangedAt, IsDeleted, IsPending FROM CloudServer WHERE {condition} ORDER BY ChangedAt DESC, Id");
            using var reader = command.ExecuteReader();
            var found = new List<T>();
            while (reader.Read())
            {
                found.Add(row(reader));
            }

            return found;
        }
    }
}
