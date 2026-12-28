namespace MatBiz.Core.Infrastructure;

/// <summary>
/// Where MatBiz keeps its own files on this computer: the connections (matbiz.db), the cache, the settings, downloaded updates and the logs. The records themselves
/// live on the MatBiz server.
///   Windows: %LocalAppData%\MatBiz
///   macOS:   ~/Library/Application Support/MatBiz
/// </summary>
public static class AppPaths
{
    /// <summary>Developers can point MatBiz to a separate folder (sample data, screenshots) with this variable.</summary>
    public const string DataDirectoryVariable = "MATBIZ_DATA_DIR";

    private static string? _dataDirectoryOverride = NullIfEmpty(Environment.GetEnvironmentVariable(DataDirectoryVariable));

    public static string DataDirectory => _dataDirectoryOverride ?? Path.Combine(UserFolder(), AppInfo.ProductName);

    /// <summary>The database of this computer (SQLite), see <see cref="Business.Database"/>.</summary>
    public static string DatabaseFile => Path.Combine(DataDirectory, "matbiz.db");

    /// <summary>The copies of the records for reading, a file per connection and company (<see cref="CacheStore"/>). May be deleted at any time.</summary>
    public static string CacheDirectory => Path.Combine(DataDirectory, "cache");

    /// <summary>
    /// The drafts that were written without the server and are not there yet, a file per connection and company (<see cref="OutboxStore"/>). They exist nowhere else, so they do not lie in the
    /// cache, which may be deleted at any time.
    /// </summary>
    public static string OutboxDirectory => Path.Combine(DataDirectory, "outbox");

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public static string UpdateDirectory => Path.Combine(DataDirectory, "updates");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>True when a developer or a test pointed MatBiz to its own folder: it is then its own instance.</summary>
    public static bool HasOverride => _dataDirectoryOverride is not null;

    /// <summary>Tests use a temporary folder.</summary>
    internal static void UseDirectoryForTests(string? directory) => _dataDirectoryOverride = directory;

    private static string UserFolder() => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
