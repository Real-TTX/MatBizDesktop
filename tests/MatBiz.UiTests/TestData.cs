using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Platform;
using MatCloud.Contract;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AvaloniaTestApplication(typeof(MatBiz.UiTests.TestApp))]

namespace MatBiz.UiTests;

public static class TestApp
{
    /// <summary>What late work of a test threw on the dispatcher (it never takes the next test with it).</summary>
    public static List<Exception> LateErrors { get; } = [];

    /// <summary>Nothing a handler threw on the dispatcher went unseen.</summary>
    public static void AssertNoLateErrors()
    {
        var errors = LateErrors.Select(error => error.ToString()).ToList();
        LateErrors.Clear();
        Assert.True(errors.Count == 0, "A handler threw on the dispatcher:\n" + string.Join("\n", errors));
    }

    // A dispatcher whose test ended must not stay the context of the thread (the next test would wait for it for ever), and an exception of late work is
    // taken, not thrown into the next test.
    public static AppBuilder BuildAvaloniaApp() => Program.BuildHeadlessApp()
        .AfterPlatformServicesSetup(_ => SynchronizationContext.SetSynchronizationContext(null))
        .AfterSetup(_ => Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            LateErrors.Add(e.Exception);
            e.Handled = true;
        });
}

/// <summary>
/// A UI test's own world: a temporary data folder, the token store in memory, no policies, the autostart in memory, no launcher, nothing opened outside. Its end fails the
/// test when a handler threw on the dispatcher, so no test can forget to look.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "matbiz-uitests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        Database.Close();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "data"));
        SettingsStore.Reset();
        DeviceKeys.UseStoreForTests(MatDesktop.MatTokenStore.InMemory());
        ServerHttp.UseHandlerForTests(new MatBiz.Tests.NoNetwork()); // a test that needs a server makes a FakeMatBiz
        Session.Reset();
        CacheKinds.Reset();
        Outbox.Reset();
        PageRegistry.Reset();
        ShellService.Reset();
        Pause.ForTests = (time, ct) => time < TimeSpan.FromSeconds(3) ? Task.CompletedTask : Task.Delay(Timeout.Infinite, ct); // the sync goes on when a test says so (SyncNowAsync)
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        AutostartService.UseInMemoryEntry(false);
        CloudKeys.UseStoreForTests(MatDesktop.MatTokenStore.InMemory());
        CloudClient.UseHandlerForTests(new MatBiz.Tests.NoNetwork()); // a test that needs MatCloud makes a FakeCloud
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the one of MatLauncher
        CloudService.Reset();
        LauncherLink.Folder = Path.Combine(Folder, "launcher");
        LauncherLink.Forget();
        AppClock.Pin(null);
        Ui.OpenExternalForTests = Opened.Add;
        InboxFolderService.Reset();
        NoticeSources.Reset();
        PrintQueue.Reset();
        IssueWatch.Reset();
        ScanInput.SilenceForTests = TimeSpan.FromMilliseconds(1); // what is typed stands in its field with the next round
        MatDesktop.MatDisplay.Probe = () => true; // the Mac that runs the tests may have its display asleep, and every update in the background would wait for it
        KeyClock.ForTests = () => TimeSpan.FromSeconds(++_keys); // whoever types in a test is no scanner, however fast the test is
        NoticeWindows.ForTests = (notice, open) => Shown.Add((notice, open)); // no window beside the one of the test
        Printing.UseForTests(Printer); // no test ever reaches a printer of this computer
    }

    private long _keys;

    public string Folder { get; }

    public List<string> Opened { get; } = [];

    /// <summary>The notices that came up, each with what a click on it does.</summary>
    public List<(Notice Notice, Action Open)> Shown { get; } = [];

    /// <summary>The usual printer of the tests; it keeps what it was sent.</summary>
    public MemoryPrinter Printer { get; } = new("Brother HL-L2350DW");

    /// <summary>Before the first test (the app reads its settings when it starts), between two and after the last one: never the data folder of the person at this computer.</summary>
    [ModuleInitializer]
    internal static void KeepOffTheRealData()
    {
        AppPaths.UseDirectoryForTests(Path.Combine(Path.GetTempPath(), "matbiz-uitests", "between"));
        CloudHandoff.Folder = Path.Combine(Path.GetTempPath(), "matbiz-uitests", "between-handoff");
        RemoteSession.ForTests = false; // whoever starts them may sit at home
    }

    public static async Task<MainWindow> WindowAsync()
    {
        var window = new MainWindow { Width = 1320, Height = 860 };
        window.Show();
        await SettleAsync();
        return window;
    }

    public static async Task SettleAsync(int rounds = 8)
    {
        for (var round = 0; round < rounds; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(20);
        }
    }

    /// <summary>Waits until something is true, in counted rounds; fails when it never is.</summary>
    public static async Task UntilAsync(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string what = "")
    {
        for (var round = 0; round < 250 && !condition(); round++)
        {
            await SettleAsync(1);
        }

        Assert.True(condition(), "It never came to: " + what);
        await SettleAsync(2); // what follows from it is drawn
    }

    /// <summary>Keeps a picture of the window for a person to look at (MATBIZ_SCREENSHOTS=&lt;folder&gt;; nothing without it).</summary>
    public static void Keep(Avalonia.Controls.TopLevel window, string name)
    {
        if (Environment.GetEnvironmentVariable("MATBIZ_SCREENSHOTS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            window.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png"));
        }
    }

    public void Dispose()
    {
        InboxFolderService.Reset();
        NoticeSources.Reset();
        NoticeWindows.Stop();
        NoticeWindows.ForTests = null;
        (KeyClock.ForTests, ScanInput.SilenceForTests, RemoteSession.ForTests) = (null, null, false);
        PrintQueue.Reset();
        IssueWatch.Reset();
        Task.Run(SyncService.StopAsync).GetAwaiter().GetResult(); // nothing of it runs on this thread
        Task.Run(ServerDirectory.SettledAsync).GetAwaiter().GetResult();
        CacheKinds.Reset();
        Outbox.Reset();
        Pause.ForTests = null;
        Ui.OpenExternalForTests = null;
        Database.Close();
        AccessPolicy.UsePolicyReaderForTests(null);
        AutostartService.UseInMemoryEntry(null);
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

        TestApp.AssertNoLateErrors();
    }
}

/// <summary>Where the sources are, for the tests that read them: the folder of MatBiz.slnx above the test run.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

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
