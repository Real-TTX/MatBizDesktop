using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>One downloadable file of a version (Windows setup, zipped Mac app).</summary>
public sealed record UpdatePackage(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("sha256")] string Sha256);

/// <summary>
/// The manifest CI publishes next to the packages in the rolling release of a channel.
/// <see cref="Setup"/>/<see cref="Sha256"/> are the Windows setup (read by every Windows version since 0.1);
/// <see cref="Packages"/> holds one package per platform ("win-x64", "osx-arm64", "osx-x64").
/// </summary>
public sealed record UpdateManifest(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("channel")] string Channel,
    [property: JsonPropertyName("buildNumber")] int BuildNumber,
    [property: JsonPropertyName("setup")] string Setup,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("publishedAt")] DateTimeOffset PublishedAt,
    [property: JsonPropertyName("packages")] Dictionary<string, UpdatePackage>? Packages = null);

/// <summary>What a check found. <see cref="CanInstall"/>: MatBiz can install the update itself; false: the person downloads it from the release page.</summary>
public sealed record UpdateCheckResult(bool IsUpdateAvailable, string Message, UpdateManifest? Manifest = null, bool CanInstall = true);

/// <summary>
/// Over-the-air updates from GitHub releases. Each channel has one rolling release whose files every build
/// replaces: "release-channel" (branch main) and "nightly-channel" (branch dev). A build only looks at its own channel;
/// local builds never update themselves.
///
/// Windows: the package is the new MatBiz.exe itself, started with "--update" (InstallService): it ends the running
/// MatBiz, replaces the program file and starts MatBiz again in the tray.
/// macOS: the package is the zipped MatBiz.app; a small script replaces the bundle once MatBiz has ended and
/// opens it again in the tray. The user data stays as it is on both.
/// Nobody asks between the check and the restart, so an installation that fails must not start over: the build is remembered before MatBiz ends
/// (<see cref="AppSettings.AttemptedUpdateBuild"/>) and never installed on its own a second time (<see cref="MayInstallAutomatically"/>).
/// </summary>
public static class UpdateService
{
    public const string ManifestFileName = "matbiz-update.json";

    /// <summary>The Windows program started by an update installs itself silently (InstallService).</summary>
    public const string WindowsUpdateArgument = "--update";

    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private static HttpClient Http = CreateHttpClient();
    private static Func<string, CancellationToken, Task> _startInstaller = StartInstallerAsync;
    private static Func<bool> _canReplaceProgram = CanReplaceProgram;

    public static DateTimeOffset? LastCheck { get; private set; }

    public static UpdateCheckResult? LastResult { get; private set; }

    /// <summary>The package name of this platform: win-x64, osx-arm64 or osx-x64.</summary>
    public static string PlatformKey { get; } =
        (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux") + "-" +
        (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64");

    public static string ReleaseTag(string channel) => $"{channel}-channel";

    public static string ManifestUrl(string channel) =>
        $"https://github.com/{AppInfo.Repository}/releases/download/{ReleaseTag(channel)}/{ManifestFileName}";

    public static string ReleasePageUrl(string channel) =>
        $"https://github.com/{AppInfo.Repository}/releases/tag/{ReleaseTag(channel)}";

    /// <summary>A Mac app only updates itself as an app bundle (not when started with "dotnet run").</summary>
    public static bool CanUpdate => !AppInfo.IsLocalBuild && !AccessPolicy.AreUpdatesDisabled && !LauncherLink.IsManaged &&
                                    (OperatingSystem.IsWindows() || (OperatingSystem.IsMacOS() && MacAppBundle.Current is not null));

    /// <summary>Whether an update may be installed without asking: MatBiz can replace itself, and this build was not tried before (then it failed).</summary>
    public static bool MayInstallAutomatically(UpdateManifest manifest) =>
        _canReplaceProgram() && SettingsService.Get().AttemptedUpdateBuild != manifest.BuildNumber;

    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureUpdatesAllowed();
        if (AppInfo.IsLocalBuild)
        {
            return Remember(new UpdateCheckResult(false, T("Lokaler Build – keine automatischen Updates.", "Local build – no automatic updates.")));
        }

        try
        {
            var manifest = await Http.GetFromJsonAsync<UpdateManifest>(ManifestUrl(AppInfo.Channel), cancellationToken);
            if (manifest is null)
            {
                return Remember(new UpdateCheckResult(false, T("Update-Information ist leer.", "The update information is empty.")));
            }

            if (!IsNewer(manifest, AppInfo.Channel, AppInfo.BuildNumber))
            {
                return Remember(new UpdateCheckResult(false, F("{0} ist aktuell.", "{0} is up to date.", AppInfo.DisplayName)));
            }

            return Remember(PackageFor(manifest, PlatformKey) is null
                ? new UpdateCheckResult(false, F("Version {0} gibt es noch nicht für dieses System ({1}).", "Version {0} isn’t available for this system yet ({1}).", manifest.Version, PlatformKey))
                : Available(manifest));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Log.Warning($"Update check failed: {exception.Message}");
            return Remember(new UpdateCheckResult(false, T("Update-Prüfung fehlgeschlagen – keine Verbindung zu GitHub?", "Checking for updates failed – no connection to GitHub?")));
        }
    }

    private static UpdateCheckResult Available(UpdateManifest manifest)
    {
        if (!_canReplaceProgram())
        {
            return new UpdateCheckResult(true, DownloadText(manifest), manifest, CanInstall: false);
        }

        return new UpdateCheckResult(true, SettingsService.Get().AttemptedUpdateBuild == manifest.BuildNumber
            ? F("Version {0} ließ sich nicht installieren: Versuch es noch einmal oder lade sie von GitHub.", "Version {0} couldn’t be installed: try again or download it from GitHub.", manifest.Version)
            : F("Version {0} ist verfügbar.", "Version {0} is available.", manifest.Version), manifest);
    }

    /// <summary>MatBiz.app lies where this person may not write: they replace it by hand.</summary>
    private static string DownloadText(UpdateManifest manifest) =>
        F("Version {0} ist da: Lade sie von GitHub und zieh MatBiz in „Programme“.", "Version {0} is out: download it from GitHub and drag MatBiz to Applications.", manifest.Version);

    private static bool CanReplaceProgram() => !OperatingSystem.IsMacOS() || MacAppBundle.CanReplace(MacAppBundle.Current, MacAppBundle.IsWritable);

    /// <summary>Same channel and a higher build number (build numbers only grow).</summary>
    public static bool IsNewer(UpdateManifest manifest, string channel, int buildNumber) =>
        string.Equals(manifest.Channel, channel, StringComparison.OrdinalIgnoreCase) && manifest.BuildNumber > buildNumber;

    /// <summary>The package of a platform; Windows falls back to the setup fields of older manifests.</summary>
    public static UpdatePackage? PackageFor(UpdateManifest manifest, string platformKey)
    {
        if (manifest.Packages?.TryGetValue(platformKey, out var package) == true)
        {
            return package;
        }

        return platformKey.StartsWith("win-", StringComparison.Ordinal) && manifest.Setup.Length > 0
            ? new UpdatePackage(manifest.Setup, manifest.Sha256)
            : null;
    }

    /// <summary>
    /// Downloads the new version, checks its SHA-256 and starts its installation. The caller ends the application
    /// right afterwards (Windows: the update would end it anyway; macOS: the bundle is replaced once it has ended).
    /// Whatever goes wrong on the way (the network, the disk, a program Windows refuses to start) is a <see cref="BusinessException"/> with a line in the log.
    /// </summary>
    /// <param name="manifest">What a check found.</param>
    /// <param name="progress">How much is here, from 0 to 1.</param>
    /// <param name="mayStart">Asked when the package is here, on the thread of the caller: the installation ends MatBiz, and a person may have begun to type meanwhile. Null: it may.</param>
    /// <param name="cancellationToken">Ends the download.</param>
    /// <returns>False: it did not start, because <paramref name="mayStart"/> said no.</returns>
    public static async Task<bool> DownloadAndStartInstallerAsync(UpdateManifest manifest, IProgress<double>? progress = null, Func<Task<bool>>? mayStart = null,
        CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureUpdatesAllowed();
        if (!_canReplaceProgram())
        {
            throw new BusinessException(DownloadText(manifest));
        }

        try
        {
            return await DownloadAndStartAsync(manifest, progress, mayStart, cancellationToken);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            Log.Error($"Update to {manifest.Version} failed", exception);
            throw new BusinessException(T("GitHub antwortet nicht.", "GitHub doesn’t answer."));
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            Log.Error($"Update to {manifest.Version} failed", exception);
            throw new BusinessException(exception.Message);
        }
    }

    private static async Task<bool> DownloadAndStartAsync(UpdateManifest manifest, IProgress<double>? progress, Func<Task<bool>>? mayStart, CancellationToken cancellationToken)
    {
        // every build replaces the package of the rolling channel: the manifest of an earlier check may name one that is gone
        manifest = await FreshManifestAsync(manifest, cancellationToken);
        var package = PackageFor(manifest, PlatformKey);
        if (package is null || !IsSafeFileName(package.File))
        {
            throw new BusinessException(T("Die Update-Information ist ungültig.", "The update information is invalid."));
        }

        Directory.CreateDirectory(AppPaths.UpdateDirectory);
        var packagePath = Path.Combine(AppPaths.UpdateDirectory, package.File);
        var url = $"https://github.com/{AppInfo.Repository}/releases/download/{ReleaseTag(manifest.Channel)}/{package.File}";

        using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = File.Create(packagePath);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                received += read;
                if (total > 0)
                {
                    progress?.Report((double)received / total);
                }
            }
        }

        // Hashing and starting the new program run off the calling (UI) thread: Windows checks a freshly downloaded,
        // unsigned program (Defender / SmartScreen) inside CreateProcess, which took 20 s once and froze the window.
        var hash = await Task.Run(() => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(packagePath))), cancellationToken);
        if (!string.Equals(hash, package.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(packagePath);
            // replaced by a newer build while it downloaded: that one (its build number is higher, so this ends)
            if (await NewerManifestAsync(manifest, cancellationToken) is { } newer)
            {
                return await DownloadAndStartAsync(newer, progress, mayStart, cancellationToken);
            }

            throw new BusinessException(T("Das heruntergeladene Update ist beschädigt (Prüfsumme stimmt nicht).", "The downloaded update is damaged (checksum doesn’t match)."));
        }

        if (mayStart is not null && !await mayStart())
        {
            return false;
        }

        Log.Info($"Starting update to {manifest.Version}");
        // before the start: MatBiz ends now, and whatever stops the installation leaves the old build, which finds this number again
        SettingsService.Remember(settings => settings with { AttemptedUpdateBuild = manifest.BuildNumber });
        await _startInstaller(packagePath, cancellationToken);
        return true;
    }

    /// <summary>Hands a checked package to the system: the setup on Windows, the script that swaps the bundle on macOS.</summary>
    private static async Task StartInstallerAsync(string packagePath, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsMacOS())
        {
            await Task.Run(() =>
            {
                if (OperatingSystem.IsMacOS())
                {
                    MacAppBundle.StartReplacement(packagePath); // unpacking takes a moment: not on the UI thread
                }
            }, cancellationToken);
            return;
        }

        var started = Stopwatch.StartNew();
        await Task.Run(() => Process.Start(new ProcessStartInfo(packagePath, WindowsUpdateArgument)
        {
            UseShellExecute = false,
            WorkingDirectory = AppPaths.UpdateDirectory,
        })?.Dispose(), cancellationToken);
        if (started.Elapsed > TimeSpan.FromSeconds(2))
        {
            Log.Info($"Starting the update took {started.Elapsed.TotalSeconds:0} s (virus scan of the new program)");
        }
    }

    /// <summary>
    /// The manifest of the channel as it is now when it names a newer build for this system than <paramref name="manifest"/>, else
    /// <paramref name="manifest"/>. The rolling release puts every build under the same address and replaces the package there; the manifest
    /// of the last check may be hours old, and its checksum no longer matches the package: every update then failed with "Prüfsumme stimmt
    /// nicht" until the next check 6 hours later (the same as in the launcher, 6 December 2026). A manifest that cannot be read now leaves
    /// <paramref name="manifest"/>.
    /// </summary>
    internal static async Task<UpdateManifest> FreshManifestAsync(UpdateManifest manifest, CancellationToken cancellationToken) =>
        await NewerManifestAsync(manifest, cancellationToken) ?? manifest;

    /// <summary>The manifest of the channel now when it names a newer build than <paramref name="manifest"/> with a package for this system; else null.</summary>
    internal static async Task<UpdateManifest?> NewerManifestAsync(UpdateManifest manifest, CancellationToken cancellationToken)
    {
        try
        {
            var now = await Http.GetFromJsonAsync<UpdateManifest>(ManifestUrl(manifest.Channel), cancellationToken);
            if (now is not null && IsNewer(now, manifest.Channel, manifest.BuildNumber) && PackageFor(now, PlatformKey) is not null)
            {
                Log.Info($"Update {manifest.Version} was replaced by {now.Version} in the channel: downloading that one");
                return now;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException ||
                                          exception is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            Log.Warning($"The update manifest could not be read again: {exception.Message}");
        }

        return null;
    }

    /// <summary>Tests answer the requests of the updater themselves (a rolling channel with a new build); disposing restores the client.</summary>
    internal static IDisposable UseHttpHandlerForTests(HttpMessageHandler handler)
    {
        var (http, lastCheck, lastResult) = (Http, LastCheck, LastResult);
        Http = new HttpClient(handler);
        return new Restore(() => (Http, LastCheck, LastResult) = (http, lastCheck, lastResult));
    }

    /// <summary>Tests see which package would start instead of starting it, and say whether MatBiz may replace itself; disposing restores both.</summary>
    internal static IDisposable UseInstallerForTests(Action<string> start, bool canReplaceProgram = true)
    {
        _startInstaller = (packagePath, _) =>
        {
            start(packagePath);
            return Task.CompletedTask;
        };
        _canReplaceProgram = () => canReplaceProgram;
        return new Restore(() => (_startInstaller, _canReplaceProgram) = (StartInstallerAsync, CanReplaceProgram));
    }

    /// <summary>As above, with a start that takes its time.</summary>
    internal static IDisposable UseSlowInstallerForTests(Func<string, Task> start)
    {
        _startInstaller = (packagePath, _) => start(packagePath);
        _canReplaceProgram = () => true;
        return new Restore(() => (_startInstaller, _canReplaceProgram) = (StartInstallerAsync, CanReplaceProgram));
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    internal static bool IsSafeFileName(string fileName) =>
        fileName.Length > 0 &&
        (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) &&
        fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !fileName.Contains("..") && !fileName.Contains('/') && !fileName.Contains('\\');

    private static UpdateCheckResult Remember(UpdateCheckResult result)
    {
        LastCheck = DateTimeOffset.Now;
        LastResult = result;
        return result;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"MatBiz/{AppInfo.BuildNumber}");
        return client;
    }
}
