using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the
/// order of every Mat tray – "MatBiz 0.1.0", the state in words, "MatBiz öffnen", "Einstellungen …", "Log-Ordner öffnen", "Update installieren …" while one
/// waits, "Beenden". Windows: a left click opens the window, the right button the menu; macOS: every click opens the menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;

    public TrayIcon(App app)
    {
        _app = app;
        _menu = new MatTrayMenu(AppInfo.DisplayName, AppInfo.Version, _app.ExitApplication)
        {
            Open = () => _app.ShowMainWindow(),
            Settings = () => _app.ShowMainWindow(window => window.ShowSettings()),
            LogFolder = () => Ui.OpenExternal(AppPaths.LogDirectory),
            State = MatState.Running,
            TooltipText = AppInfo.Tagline,
        };
        _tray = new MatTray(app, _menu, Mark());
    }

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://MatBiz/Assets/tray-macos.png" : "avares://MatBiz/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _menu.InstallUpdate = available ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _tray.Refresh();
    }

    /// <summary>A notification of MatBiz's own (TRAY-04: only for what the user did not cause); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow());

    public void Dispose() => _tray.Dispose();
}
