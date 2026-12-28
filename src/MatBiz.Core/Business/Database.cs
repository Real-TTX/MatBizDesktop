using Microsoft.Data.Sqlite;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Core.Business;

/// <summary>
/// The database of this computer (matbiz.db, SQLite) in the data folder, one connection for the whole program. It holds what belongs to this computer (from D-02 on
/// the connections to MatBiz servers), never the records of a company. Whoever reads or writes holds <see cref="Gate"/>.
/// </summary>
public static class Database
{
    private static SqliteConnection? _connection;
    private static string? _openedPath;

    /// <summary>One caller at a time: a SQLite connection is not made for several threads.</summary>
    internal static Lock Gate { get; } = new();

    /// <summary>The open connection; opened on first use and again when the data folder changed (tests).</summary>
    internal static SqliteConnection Connection
    {
        get
        {
            var path = AppPaths.DatabaseFile;
            if (_connection is not null && string.Equals(_openedPath, path, StringComparison.Ordinal))
            {
                return _connection;
            }

            Close();
            Directory.CreateDirectory(AppPaths.DataDirectory);
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            try
            {
                connection.Open();
                Execute(connection, "PRAGMA journal_mode = WAL");
                Execute(connection, "PRAGMA busy_timeout = 5000");
                AppStore.Prepare(connection);
                ServerListStore.Prepare(connection);
                InboxStore.Prepare(connection);
                PrintStore.Prepare(connection);
            }
            catch
            {
                connection.Dispose();
                throw;
            }

            _connection = connection;
            _openedPath = path;
            return connection;
        }
    }

    /// <summary>Opens the database and returns the version of SQLite (the self test: the native library is in the package and works).</summary>
    public static string Open()
    {
        lock (Gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT sqlite_version()";
            return (string)command.ExecuteScalar()!;
        }
    }

    /// <summary>Closes the store of this computer: when the app ends and between tests.</summary>
    public static void Close()
    {
        lock (Gate)
        {
            _connection?.Dispose();
            _connection = null;
            _openedPath = null;
        }
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
