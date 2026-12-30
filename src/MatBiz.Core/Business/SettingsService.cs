using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here before it is saved; the UI only offers.
/// <see cref="Changed"/> tells the app (theme, tray, updates) what is new.
/// </summary>
public static class SettingsService
{
    /// <summary>The server is never asked for changes more often than this (seconds).</summary>
    public const int ShortestSyncInterval = 3;

    /// <summary>The bounds of what counts as a scan: with more time between the letters, or fewer of them, typing would be one.</summary>
    public const int ShortestScanGap = 10;

    public const int LongestScanGap = 60;
    public const int ShortestCode = 4;
    public const int LongestCode = 20;

    /// <summary>Raised after every saved change (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>The pause between two questions for changes, whatever somebody wrote into settings.json.</summary>
    public static TimeSpan SyncInterval => TimeSpan.FromSeconds(Math.Clamp(Get().SyncIntervalSeconds, ShortestSyncInterval, 3600));

    /// <summary>Changes the settings a person makes. The sign-in at MatCloud is none of them: resetting everything keeps it.</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change) => Save(current =>
    {
        var next = change(current);
        return Enum.IsDefined(next.Theme)
            ? next with
            {
                Cloud = current.Cloud, ScanGapMilliseconds = Math.Clamp(next.ScanGapMilliseconds, ShortestScanGap, LongestScanGap), ScanShortestCode = Math.Clamp(next.ScanShortestCode, ShortestCode, LongestCode),
            }
            : throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice doesn’t exist."), nameof(AppSettings.Theme));
    });

    /// <summary>Things the app remembers by itself (window size, the places of the windows beside it, folded menu, first start, the last update it tried); everything else stays as it is.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change) => Save(current =>
    {
        var next = change(current);
        return current with
        {
            WindowWidth = Math.Clamp(next.WindowWidth, 860, 4000),
            WindowHeight = Math.Clamp(next.WindowHeight, 600, 3000),
            IsSidebarCollapsed = next.IsSidebarCollapsed,
            WindowPlaces = next.WindowPlaces ?? new Dictionary<string, WindowPlace>(),
            FirstStartDone = next.FirstStartDone,
            AttemptedUpdateBuild = next.AttemptedUpdateBuild,
        };
    });

    private static AppSettings Save(Func<AppSettings, AppSettings> change)
    {
        var saved = SettingsStore.Update(change);
        Changed?.Invoke(null, saved);
        return saved;
    }
}
