using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MatDesktop;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Platform;
using MatBiz.Pages;

namespace MatBiz;

/// <summary>
/// The main window: the start page, the connections, the settings and About in one window. Closing it ends MatBiz, or only hides it while "Anwendung ins Tray minimieren" is on.
/// Keys: Ctrl/Cmd+1 the start page, +, the settings, +B fold the menu, Esc back.
/// </summary>
public partial class MainWindow : MatWindow
{
    private const string StartKey = "start";
    private const string ConnectionsKey = "connections";
    private const string SettingsKey = "settings";

    private readonly StartPage _start = new();
    private readonly Lazy<ConnectionsPage> _connections = new(() => new ConnectionsPage());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly Avalonia.Threading.DispatcherTimer _sizeTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly Controls.SyncStateRows _syncState = new();
    private Control? _previous;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };

        Sidebar.Model = new MatNavModel([new MatNavSection(null, [new MatNavEntry(StartKey, "home", T("Start", "Home"), $"{Ui.CommandKey.Name}+1")])])
        {
            Bottom =
            [
                new MatNavEntry(ConnectionsKey, "plug", T("Verbindungen", "Connections")),
                new MatNavEntry(SettingsKey, "settings", T("Einstellungen", "Settings"), $"{Ui.CommandKey.Name}+,"),
            ],
        };
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.FoldShortcut = $"{Ui.CommandKey.Name}+B";
        Sidebar.IsFolded = _syncState.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.Foot = _syncState;
        Sidebar.EntryInvoked += (_, key) => Navigate(key);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowSettings(SettingsPage.UpdatesTab);
        Sidebar.FoldChanged += (_, folded) =>
        {
            _syncState.IsFolded = folded;
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
        };
        ShowStart();

        _sizeTimer.Tick += (_, _) =>
        {
            _sizeTimer.Stop();
            if (WindowState == WindowState.Normal)
            {
                SettingsService.Remember(current => current with { WindowWidth = Width, WindowHeight = Height });
            }
        };
        Resized += (_, _) =>
        {
            _sizeTimer.Stop();
            _sizeTimer.Start();
        };

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        // Esc last: an open list or menu closes first
        AddHandler(KeyDownEvent, OnKeyDownLast, RoutingStrategies.Bubble);
        UpdateCoordinator.Checked += OnUpdateChecked;
        Closed += (_, _) =>
        {
            _sizeTimer.Stop();
            UpdateCoordinator.Checked -= OnUpdateChecked;
        };
        ShowWaitingUpdate();
    }

    /// <summary>
    /// Raised when closing the window should end MatBiz ("Anwendung ins Tray minimieren" is off); App ends it. Tests listen here instead of
    /// ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    /// <summary>The menu at the left.</summary>
    public MatNav Menu => Sidebar;

    /// <summary>The version at the foot of the menu (<c>Version 0.1.0 · nightly</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public SettingsPage SettingsPage => _settings.Value;

    /// <summary>The company in the middle of the title bar.</summary>
    public Controls.CompanySwitch CompanySwitch => Company;

    /// <summary>The state of the connection at the foot of the menu.</summary>
    public Controls.SyncStateRows SyncState => _syncState;

    public object? CurrentPage => PageHost.Content;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    // ---------------------------------------------------------------------------------------------------------------- pages

    public void ShowStart() => ShowPage(_start);

    public void ShowConnections() => ShowPage(_connections.Value);

    /// <summary>The form of a connection; null connects a server.</summary>
    public void ShowConnection(Guid? id) => ShowPage(new ConnectionForm(id));

    public void ShowSettings(string? tab = null)
    {
        ShowPage(_settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout() => ShowPage(_about.Value);

    /// <summary>Back to the page before this one (the start page when there is none).</summary>
    public void GoBack()
    {
        ShowPage(_previous ?? _start);
        _previous = null;
    }

    private void Navigate(string key)
    {
        switch (key)
        {
            case ConnectionsKey:
                ShowConnections();
                break;
            case SettingsKey:
                ShowSettings();
                break;
            default:
                ShowStart();
                break;
        }
    }

    private void ShowPage(Control page)
    {
        if (PageHost.Content is Control current && current != page)
        {
            _previous = current;
        }

        Sidebar.CurrentKey = page switch
        {
            StartPage => StartKey,
            ConnectionsPage or ConnectionForm => ConnectionsKey,
            Pages.SettingsPage => SettingsKey,
            _ => null,
        };
        PageHost.Content = page;
    }

    // ---------------------------------------------------------------------------------------------------------------- closing, keys, updates

    /// <summary>The X, Alt+F4 and Cmd+W: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else MatBiz ends.</summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Hide();
        TrayBehavior.ApplyDock(windowShown: false);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The system logs off or restarts, or "Beenden" in the Dock: a window that stays open would refuse that for the whole computer.
        var programEnds = IsExiting || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;
        if (!programEnds)
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var withCommand = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        switch (e.Key)
        {
            case Key.D1 when withCommand:
                e.Handled = true;
                ShowStart();
                break;
            case Key.OemComma when withCommand:
                e.Handled = true;
                ShowSettings();
                break;
            case Key.B when withCommand:
                e.Handled = true;
                ToggleSidebar();
                break;
        }
    }

    private void OnKeyDownLast(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && OwnedWindows.Count == 0 && PageHost.Content is not StartPage)
        {
            e.Handled = true;
            GoBack();
        }
    }

    private void OnUpdateChecked(object? sender, UpdateCheckResult result) => Ui.Post(ShowWaitingUpdate);

    private void ShowWaitingUpdate() =>
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
}
