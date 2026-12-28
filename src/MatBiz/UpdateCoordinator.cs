using Avalonia.Threading;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;

namespace MatBiz;

/// <summary>
/// When to look for updates and what to do with one: check shortly after start and every 6 hours (when enabled),
/// install on its own with "full auto update", otherwise only point to it (tray, settings) – also when MatBiz cannot replace itself or this build failed before.
/// An installation ends MatBiz: while the window holds input that nobody saved, one in the background waits (also for a sign-in and for the printer), and one a person starts asks first. Once it starts, the window takes
/// no input any more.
/// </summary>
internal static class UpdateCoordinator
{
    private static readonly DispatcherTimer Timer = new() { Interval = UpdateService.CheckInterval };
    private static readonly DispatcherTimer InputTimer = NewInputTimer();
    private static MainWindow? _window;
    private static bool _isInstalling;

    /// <summary>Raised on the UI thread with the newest result.</summary>
    public static event EventHandler<UpdateCheckResult>? Checked;

    /// <summary>Ends MatBiz once an installation has started; the tests end nothing.</summary>
    internal static Action Exit { get; set; } = EndProgram;

    /// <summary>An update waits for input that nobody saved yet (tests).</summary>
    internal static bool IsWaitingForInput => InputTimer.IsEnabled;

    private static bool IsInUse => _window?.IsInUse == true || IsPrinting || InboxFolderService.IsSending;

    /// <summary>An installation would end what is on its way to a printer.</summary>
    private static bool IsPrinting => PrintQueue.Jobs.Count > 0;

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

    /// <summary>The window whose input an installation would end; it says so itself when it is made, and that it is gone when it closes.</summary>
    internal static void Watch(MainWindow window) => _window = window;

    internal static void Unwatch(MainWindow window)
    {
        if (_window == window)
        {
            _window = null;
            InputTimer.Stop();
        }
    }

    internal static void EndProgram() => App.Instance.ExitApplication();

    /// <summary>
    /// "Jetzt installieren": asks for input that nobody saved, downloads, asks once more for what was typed meanwhile, starts the installation and ends MatBiz; the update starts it again.
    /// False: the person keeps their input, nothing was started.
    /// </summary>
    public static async Task<bool> InstallAsync(UpdateManifest manifest, IProgress<double>? progress = null) =>
        await (_window?.LetInputGoAsync() ?? Task.FromResult(true)) && await InstallAsync(manifest, progress, () => _window?.MayEndAsync() ?? Task.FromResult(true)); // what is printed now is through by then

    private static async Task<bool> InstallAsync(UpdateManifest manifest, IProgress<double>? progress, Func<Task<bool>> mayStart)
    {
        IDisposable? held = null;
        try
        {
            if (!await UpdateService.DownloadAndStartInstallerAsync(manifest, progress, MayStartAsync))
            {
                return false;
            }
        }
        catch
        {
            held?.Dispose(); // MatBiz goes on
            throw;
        }

        Exit();
        return true;

        async Task<bool> MayStartAsync()
        {
            if (!await mayStart())
            {
                return false;
            }

            held = _window?.HoldForUpdate();
            return true;
        }
    }

    /// <summary>The background check installs this update itself; else MatBiz only points to it.</summary>
    public static bool InstallsWithoutAsking(UpdateManifest manifest) =>
        SettingsService.Get().InstallUpdatesAutomatically && UpdateService.MayInstallAutomatically(manifest);

    /// <summary>
    /// What the notification about a found update says; null when there is none or MatBiz installs it by itself at once. Where MatBiz cannot replace itself it promises no installation, it names the
    /// way: the download on GitHub.
    /// </summary>
    internal static string? Announcement(UpdateCheckResult result) => result is not { IsUpdateAvailable: true, Manifest: { } manifest } ? null
        : InstallsWithoutAsking(manifest) ? !IsInUse ? null
            : _window?.HasUnsavedInput == true ? F("{0} {1} wartet, bis deine Eingaben gespeichert sind.", "{0} {1} waits until your input is saved.", AppInfo.DisplayName, manifest.Version)
            : _window?.IsSigningIn == true ? F("{0} {1} wartet, bis du angemeldet bist.", "{0} {1} waits until you are signed in.", AppInfo.DisplayName, manifest.Version)
            : IsPrinting ? F("{0} {1} wartet, bis alles gedruckt ist.", "{0} {1} waits until everything is printed.", AppInfo.DisplayName, manifest.Version)
            : F("{0} {1} wartet, bis alle Dateien hochgeladen sind.", "{0} {1} waits until all files are uploaded.", AppInfo.DisplayName, manifest.Version)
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

        if (!SettingsService.Get().CheckForUpdates || _isInstalling)
        {
            return;
        }

        try
        {
            InputTimer.Stop();
            var result = await CheckAsync();
            if (result is not { IsUpdateAvailable: true, Manifest: { } manifest } || !InstallsWithoutAsking(manifest))
            {
                return;
            }

            if (IsInUse)
            {
                InputTimer.Start(); // the notification says that it waits
                return;
            }

            Log.Info($"Full auto update: installing {manifest.Version}");
            _isInstalling = true;
            if (!await InstallAsync(manifest, null, () => Task.FromResult(!IsInUse)))
            {
                InputTimer.Start(); // somebody began to type while it was downloaded
                Checked?.Invoke(null, result);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or Core.Models.BusinessException)
        {
            Log.Warning($"Automatic update failed: {exception.Message}");
        }
        finally
        {
            _isInstalling = false;
        }
    }

    /// <summary>Goes on with an update that waits, as soon as there is no input any more.</summary>
    internal static async Task GoOnAfterInputAsync()
    {
        if (!IsInUse)
        {
            await CheckInBackgroundAsync();
        }
    }

    private static DispatcherTimer NewInputTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        timer.Tick += async (_, _) => await GoOnAfterInputAsync();
        return timer;
    }
}
