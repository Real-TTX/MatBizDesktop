using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;

namespace MatBiz;

internal static class Program
{
    /// <summary>
    /// One program for everything (App decides): the application and - on Windows - its setup.
    /// The application ends through "Beenden" (tray / menu bar), or when its window closes while "Anwendung ins Tray minimieren" is off
    /// (TrayBehavior).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // A restart (the language of the settings): wait until the old process has ended, so this one is the first instance.
        args = MatDesktop.MatRestart.WaitForPrevious(args);

        // First of all: no error ends MatBiz without a report (and on Windows a message box).
        var isSnapshot = args.Contains(Snapshot.Argument);
        var isSelfTest = args.Contains(SelfTest.Argument);
        ProblemReports.Install(showMessageBox: !isSelfTest && !isSnapshot);

        // The self test and the snapshots work in a fresh folder of their own (before anything reads the data folder).
        if (isSelfTest || isSnapshot)
        {
            Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable,
                Path.Combine(Path.GetTempPath(), isSnapshot ? "matbiz-snapshot" : "matbiz-self-test", Guid.NewGuid().ToString("N")));
        }

        // The snapshots draw the windows headless: no screen, no tray, no shortcut, no single-instance check.
        if (isSnapshot)
        {
            return Snapshot.Run(args);
        }

        var builder = isSelfTest && args.Contains(SelfTest.HeadlessArgument) ? BuildHeadlessApp() : BuildAvaloniaApp();
        // A Mac opens no window while its display sleeps (Avalonia cannot start): the start waits until somebody wakes it.
        MatDesktop.MatDisplay.WaitUntilOn(args);
        return builder.StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>Also used by the XAML previewer.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // "Anwendung ins Tray minimieren" on: it starts in the menu bar only, the Dock shows it while its window is open (TrayBehavior);
            // off: an ordinary app in the Dock. The menu of the program has its own items in German (ausblenden, beenden …: MatAppMenu reads
            // DisableDefaultApplicationMenuItems; no UseMatAppMenu, whose options would replace these).
            .With(new MacOSPlatformOptions
            {
                ShowInDock = !SettingsService.Get().MinimizeToTray,
                DisableDefaultApplicationMenuItems = true,
            })
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .LogToTrace();

    /// <summary>The app without a screen, with real pixels: the snapshots, and the self test on a computer where no window may appear.</summary>
    public static AppBuilder BuildHeadlessApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
