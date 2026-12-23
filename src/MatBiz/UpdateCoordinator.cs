using Avalonia.Threading;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;

namespace MatBiz;

/// <summary>
/// When to look for updates and what to do with one: check shortly after start and every 6 hours (when enabled),
/// install on its own with "full auto update", otherwise only point to it (tray, settings) – also when MatBiz cannot replace itself or this build failed before.
/// </summary>
internal static class UpdateCoordinator
{
    private static readonly DispatcherTimer Timer = new() { Interval = UpdateService.CheckInterval };

    /// <summary>Raised on the UI thread with the newest result.</summary>
    public static event EventHandler<UpdateCheckResult>? Checked;

    public static void Start()
    {
        if (!UpdateService.CanUpdate)
        {
            return;
        }

        Timer.Tick += async (_, _) => await CheckInBackgroundAsync();
        Timer.Start();

        // The first check waits a bit: the sign-in has more important things to do.
        DispatcherTimer.RunOnce(() => _ = CheckInBackgroundAsync(), TimeSpan.FromSeconds(45));
    }

    public static async Task<UpdateCheckResult> CheckAsync()
    {
        var result = await UpdateService.CheckAsync();
        Checked?.Invoke(null, result);
        return result;
    }

    /// <summary>Downloads and starts the installation, then ends MatBiz; the update starts it again.</summary>
    public static async Task InstallAsync(UpdateManifest manifest, IProgress<double>? progress = null)
    {
        await UpdateService.DownloadAndStartInstallerAsync(manifest, progress);
        App.Instance.ExitApplication();
    }

    /// <summary>The background check installs this update itself; else MatBiz only points to it.</summary>
    public static bool InstallsWithoutAsking(UpdateManifest manifest) =>
        SettingsService.Get().InstallUpdatesAutomatically && UpdateService.MayInstallAutomatically(manifest);

    /// <summary>
    /// What the notification about a found update says; null when there is none or MatBiz installs it by itself. Where MatBiz cannot replace itself it promises no installation, it names the
    /// way: the download on GitHub.
    /// </summary>
    internal static string? Announcement(UpdateCheckResult result) => result is not { IsUpdateAvailable: true, Manifest: { } manifest } || InstallsWithoutAsking(manifest)
        ? null
        : result.CanInstall
            ? F("{0} {1} kann installiert werden (Einstellungen › Updates).", "{0} {1} can be installed (Settings › Updates).", AppInfo.DisplayName, manifest.Version)
            : result.Message;

    internal static async Task CheckInBackgroundAsync()
    {
        // The new version could not start while the display of a Mac sleeps: the update waits for it, and this one works through the night.
        if (MatDesktop.MatDisplay.PostponeUntilOn(CheckInBackgroundAsync))
        {
            return;
        }

        if (!SettingsService.Get().CheckForUpdates)
        {
            return;
        }

        try
        {
            var result = await CheckAsync();
            if (result is { IsUpdateAvailable: true, Manifest: { } manifest } && InstallsWithoutAsking(manifest))
            {
                Log.Info($"Full auto update: installing {manifest.Version}");
                await InstallAsync(manifest);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or Core.Models.BusinessException)
        {
            Log.Warning($"Automatic update failed: {exception.Message}");
        }
    }
}
