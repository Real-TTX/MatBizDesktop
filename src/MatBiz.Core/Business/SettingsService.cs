using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here before it is saved; the UI only offers.
/// <see cref="Changed"/> tells the app (theme, tray, updates) what is new.
/// </summary>
public static class SettingsService
{
    /// <summary>Raised after every saved change (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>Changes the settings a person makes.</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change) => Save(current =>
    {
        var next = change(current);
        return Enum.IsDefined(next.Theme)
            ? next
            : throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice doesn’t exist."), nameof(AppSettings.Theme));
    });

    /// <summary>Things the app remembers by itself (window size, folded menu, first start, the last update it tried); everything else stays as it is.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change) => Save(current =>
    {
        var next = change(current);
        return current with
        {
            WindowWidth = Math.Clamp(next.WindowWidth, 960, 4000),
            WindowHeight = Math.Clamp(next.WindowHeight, 600, 3000),
            IsSidebarCollapsed = next.IsSidebarCollapsed,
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
