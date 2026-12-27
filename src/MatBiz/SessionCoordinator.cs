using Avalonia.Threading;
using MatBiz.Core.Business;

namespace MatBiz;

/// <summary>
/// When to ask the server who is signed in: at the start of the program, then every quarter of an hour, and every minute as long as it has not answered. What a person does (check, change the
/// company, sign in) asks by itself. MatCloud is asked at the start, and again a quarter of an hour after it could not be reached. From the start on <see cref="SyncService"/> keeps the cache of the open company up to date.
/// </summary>
internal static class SessionCoordinator
{
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMinutes(1) };

    public static void Start()
    {
        Timer.Tick += async (_, _) =>
        {
            await RefreshIfDueAsync();
            await StartCloudIfDueAsync();
        };
        Timer.Start();
        ModulePages.RegisterKinds(); // before the first cache is opened
        SyncService.Start();
        Lookups.Start();
        InboxFolderService.Start();
        NoticeSources.Start();
        Ui.Post(async () => await ConnectionService.OpenLastAsync());
        _ = CloudService.StartAsync(); // in the background, the window waits for nothing
    }

    /// <summary>The program ends.</summary>
    public static void Stop()
    {
        Timer.Stop();
        NoticeSources.Stop();
        InboxFolderService.Stop();
        Lookups.Stop();
        SyncService.Stop();
    }

    internal static Task StartCloudIfDueAsync() => CloudService.IsDue ? CloudService.StartAsync() : Task.CompletedTask;

    internal static Task RefreshIfDueAsync() => Session.IsDue ? ConnectionService.QuietlyAsync(() => Session.RefreshAsync()) : Task.CompletedTask;
}
