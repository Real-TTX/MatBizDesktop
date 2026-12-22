using System.Runtime.CompilerServices;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Platform;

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
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        FileSystemActions.ForTests = (_, _) => { };
        AppClock.Pin(null);
    }

    public string Folder { get; }

    /// <summary>Before the first test, between two and after the last one: never the data folder of the person at this computer.</summary>
    [ModuleInitializer]
    internal static void KeepOffTheRealData() => AppPaths.UseDirectoryForTests(Path.Combine(Path.GetTempPath(), "matbiz-tests", "between"));

    public void Dispose()
    {
        Database.Close();
        FileSystemActions.ForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        SettingsStore.Reset();
        KeepOffTheRealData();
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
