using MatBiz.Core.Business;
using Microsoft.Data.Sqlite;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// The documents that wait for a printer of this computer (table <c>PrintWaiting</c> in matbiz.db), written before the first try and deleted when the paper is out: a program that ends in the middle says at
/// its next start what is missing. Only ids; what the document is about stays in the cache of its company.
/// </summary>
internal static class PrintStore
{
    internal static void Prepare(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS PrintWaiting (
              Id TEXT NOT NULL PRIMARY KEY,
              ConnectionId TEXT NOT NULL,
              CompanyId TEXT NOT NULL,
              Type TEXT NOT NULL,
              DocumentId TEXT NOT NULL)
            """;
        command.ExecuteNonQuery();
    }

    public static IReadOnlyList<PrintNote> All()
    {
        lock (Database.Gate)
        {
            using var command = Database.Connection.CreateCommand();
            command.CommandText = "SELECT Id, ConnectionId, CompanyId, Type, DocumentId FROM PrintWaiting ORDER BY rowid";
            using var reader = command.ExecuteReader();
            List<PrintNote> notes = [];
            while (reader.Read())
            {
                notes.Add(new PrintNote(Guid.Parse(reader.GetString(1)), Guid.Parse(reader.GetString(2)), reader.GetString(3), Guid.Parse(reader.GetString(4))) { Id = Guid.Parse(reader.GetString(0)) });
            }

            return notes;
        }
    }

    public static void Save(PrintNote note) => AppStore.Execute("INSERT OR REPLACE INTO PrintWaiting (Id, ConnectionId, CompanyId, Type, DocumentId) VALUES ($id, $connection, $company, $type, $document)",
        ("$id", AppStore.Text(note.Id)), ("$connection", AppStore.Text(note.Connection)), ("$company", AppStore.Text(note.Company)), ("$type", note.Type), ("$document", AppStore.Text(note.Document)));

    public static void Delete(Guid id) => AppStore.Execute("DELETE FROM PrintWaiting WHERE Id = $id", ("$id", AppStore.Text(id)));
}
