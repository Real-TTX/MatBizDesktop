namespace MatBiz.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>Where a window stood the last time: its corner in pixels of the screen, its size without them, and <c>Normal</c>, <c>Maximized</c> or <c>FullScreen</c>.</summary>
public sealed record WindowPlace(int? X, int? Y, double Width, double Height, string Mode);

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The language of the program: <c>de</c>, <c>en</c> or null (the system decides). It takes effect at the next start (MatDesktop's MatLanguage).</summary>
    public string? Language { get; init; }

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends MatBiz and a start
    /// in the background shows the window. Off by default: MatBiz is an ordinary program.
    /// </summary>
    public bool MinimizeToTray { get; init; }

    /// <summary>"Hinweise anzeigen": what somebody did not cause (a new notification, a print that failed) comes up at the edge of the screen.</summary>
    public bool ShowNotices { get; init; } = true;

    // ---- Printing ----

    /// <summary>Where each kind of document is printed; a kind that is not here asks before it prints, on the usual printer.</summary>
    public IReadOnlyList<DocumentPrinting> Printing { get; init; } = [];

    /// <summary>The printer of the labels and the format chosen last.</summary>
    public LabelPrinting Labels { get; init; } = new();

    // ---- Scanner ----

    /// <summary>A scanner sends its letters faster than this (milliseconds), a person never does.</summary>
    public int ScanGapMilliseconds { get; init; } = 30;

    /// <summary>The shortest code a scanner sends.</summary>
    public int ScanShortestCode { get; init; } = 6;

    // ---- Incoming folder ----

    /// <summary>The folders whose files go to the server as invoices of suppliers, one for each connection and company.</summary>
    public IReadOnlyList<InboxFolder> InboxFolders { get; init; } = [];

    // ---- Sync ----

    /// <summary>The seconds between two questions for changes (settings.json only, at least <see cref="Business.SettingsService.ShortestSyncInterval"/>).</summary>
    public int SyncIntervalSeconds { get; init; } = 10;

    /// <summary>
    /// "Entwürfe ohne Netz erlauben": drafts of quotes, orders and invoices are saved on this computer while the server is away and go there later. Off: nothing is saved without the server; what
    /// waits already still goes there.
    /// </summary>
    public bool AllowOfflineDrafts { get; init; } = true;

    // ---- MatCloud ----

    /// <summary>The account of MatCloud this computer is signed in with; null: none. Only <see cref="Business.CloudService"/> changes it, resetting the settings keeps it.</summary>
    public CloudAccount? Cloud { get; init; }

    // ---- Updates ----

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it).</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    // ---- Remembered by the app ----

    /// <summary>Size of the main window (device-independent pixels).</summary>
    public double WindowWidth { get; init; } = 1320;

    public double WindowHeight { get; init; } = 860;

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }

    /// <summary>Where the windows beside the main one stand, by their kind (a document, a contact, an item, a list).</summary>
    public IReadOnlyDictionary<string, WindowPlace> WindowPlaces { get; init; } = new Dictionary<string, WindowPlace>();

    public bool FirstStartDone { get; init; }

    /// <summary>
    /// The build an update was last started for. MatBiz still being older than it means that the installation failed: this build is not installed
    /// automatically again (UpdateService.MayInstallAutomatically), else MatBiz would end and start over and over.
    /// </summary>
    public int AttemptedUpdateBuild { get; init; }
}
