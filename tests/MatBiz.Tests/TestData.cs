using System.Runtime.CompilerServices;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Platform;
using MatCloud.Contract;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MatBiz.Tests;

/// <summary>
/// A test's own world: a temporary folder with its own data folder, the token store in memory, no policies, no file system actions, no launcher.
/// Tests never touch real data, the Keychain, the registry (but <c>HKCU\Software\MatBizTests</c>) or LaunchAgents.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "matbiz-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        Database.Close();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "data"));
        SettingsStore.Reset();
        DeviceKeys.UseStoreForTests(MatDesktop.MatTokenStore.InMemory());
        ServerHttp.UseHandlerForTests(new NoNetwork()); // a test that needs a server makes a FakeMatBiz
        Session.Reset();
        InboxFolderService.Reset();
        NoticeSources.Reset();
        PrintQueue.Reset();
        CacheKinds.Reset();
        Outbox.Reset();
        Pause.ForTests = (time, ct) => time < TimeSpan.FromSeconds(3) ? Task.CompletedTask : Task.Delay(Timeout.Infinite, ct); // the sync goes on when a test says so (SyncNowAsync)
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CloudKeys.UseStoreForTests(MatDesktop.MatTokenStore.InMemory());
        CloudClient.UseHandlerForTests(new NoNetwork()); // a test that needs MatCloud makes a FakeCloud
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the one of MatLauncher
        CloudService.Reset();
        LauncherLink.Folder = Path.Combine(Folder, "launcher");
        LauncherLink.Forget();
        FileSystemActions.ForTests = (_, _) => { };
        AppClock.Pin(null);
    }

    public string Folder { get; }

    /// <summary>Before the first test, between two and after the last one: never the data folder of the person at this computer.</summary>
    [ModuleInitializer]
    internal static void KeepOffTheRealData()
    {
        AppPaths.UseDirectoryForTests(Path.Combine(Path.GetTempPath(), "matbiz-tests", "between"));
        CloudHandoff.Folder = Path.Combine(Path.GetTempPath(), "matbiz-tests", "between-handoff");
    }

    public void Dispose()
    {
        InboxFolderService.Reset();
        NoticeSources.Reset();
        PrintQueue.Reset();
        Task.Run(SyncService.StopAsync).GetAwaiter().GetResult(); // nothing of it runs on this thread
        Task.Run(ServerDirectory.SettledAsync).GetAwaiter().GetResult();
        CacheKinds.Reset();
        Outbox.Reset();
        Pause.ForTests = null;
        Database.Close();
        FileSystemActions.ForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        DeviceKeys.UseStoreForTests(null);
        ServerHttp.UseHandlerForTests(null);
        Session.Reset();
        CloudKeys.UseStoreForTests(null);
        CloudClient.UseHandlerForTests(null);
        CloudService.Reset();
        LauncherLink.Folder = LauncherLink.DefaultFolder();
        LauncherLink.Forget();
        SettingsStore.Reset();
        KeepOffTheRealData();
        AppInfo.Pin(null);
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Reports at once, where it is called.</summary>
internal sealed class Report<T>(Action<T> report) : IProgress<T>
{
    void IProgress<T>.Report(T value) => report(value);
}

/// <summary>Where the sources are, for the tests that read them: the folder of MatBiz.slnx above the test run.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    /// <summary>A file of the repository with LF line ends, whatever git made of them.</summary>
    public static string Read(params string[] path) => File.ReadAllText(Path.Combine([Root, .. path])).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "MatBiz.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("MatBiz.slnx was not found above " + AppContext.BaseDirectory);
    }
}
