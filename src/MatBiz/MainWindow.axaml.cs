using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using MatDesktop;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Core.Platform;
using MatBiz.Pages;

namespace MatBiz;

/// <summary>
/// The main window: the menu of the open company (<see cref="NavModel"/>), "Heute", the search, the pages of the modules (<see cref="PageRegistry"/>), the connections, the settings and About in one
/// window. An entry this client has no page for opens in the browser. A document, a contact, an item or a list can stand in a window of its own beside it (<see cref="Sides"/>). Closing it ends MatBiz, or only hides it while "Anwendung ins Tray minimieren" is on.
/// Keys: <see cref="Shortcuts"/>, and Esc back.
/// </summary>
public partial class MainWindow : PageWindow
{
    private readonly TodayPage _today = new();
    private readonly Lazy<SearchPage> _search = new(() => new SearchPage());
    private readonly Lazy<ConnectionsPage> _connections = new(() => new ConnectionsPage());
    private readonly Lazy<OutboxPage> _outbox = new(() => new OutboxPage());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly DispatcherTimer _sizeTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly Controls.SyncStateRows _syncState = new();
    private readonly Controls.FreshAnswer _menu;
    private readonly Dictionary<string, Control> _pages = new(StringComparer.Ordinal); // of the modules, for the company that is open
    private NavEntry? _left; // its page was open when the company changed; the menu of the new one has not said yet whether it is there
    private NavModel _model = NavModel.Build(null, null);
    private object? _client; // the connection and company the pages belong to
    private string _drawnMenu = "";

    public MainWindow()
    {
        InitializeComponent();
        var settings = SettingsService.Get();
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };

        Sides = new SideWindows(this);
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.FoldShortcut = Shortcuts.Name("B");
        Sidebar.IsFolded = _syncState.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.Foot = _syncState;
        Sidebar.EntryInvoked += (_, key) => Show(key);
        NewWindow.OfferFor(Sidebar, this);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowSettings(SettingsPage.UpdatesTab);
        Sidebar.FoldChanged += (_, folded) =>
        {
            _syncState.IsFolded = folded;
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
        };
        _client = Session.Client;
        BuildMenu();
        Begin(PageHost, new Place(NavKeys.Today, _today, null));
        _menu = new Controls.FreshAnswer(Sidebar, LoadMenuAsync);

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

        UpdateCoordinator.Watch(this);
        UpdateCoordinator.Checked += OnUpdateChecked;
        Session.Changed += OnSessionChanged;
        Cache.Changed += OnCacheChanged;
        PrintFailures.Follow();
        Closed += (_, _) =>
        {
            Sides.CloseAll();
            PrintFailures.Unfollow();
            _sizeTimer.Stop();
            UpdateCoordinator.Unwatch(this);
            UpdateCoordinator.Checked -= OnUpdateChecked;
            Session.Changed -= OnSessionChanged;
            Cache.Changed -= OnCacheChanged;
        };
        ShowWaitingUpdate();
    }

    /// <summary>
    /// Raised when MatBiz should end: the window was closed ("Anwendung ins Tray minimieren" is off), or the person chose "Beenden" (<see cref="Quit"/>). App ends it. Tests listen here instead of
    /// ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>Raised when MatBiz should start again (<see cref="Restart"/>); App does it.</summary>
    public event EventHandler? RestartRequested;

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    /// <summary>The menu at the left.</summary>
    public MatNav Menu => Sidebar;

    /// <summary>The version at the foot of the menu (<c>Version 0.1.0 · nightly</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public SettingsPage SettingsPage => _settings.Value;

    /// <summary>The menu of the open company as data: which pages there are and which of them open in the browser.</summary>
    public override NavModel Model => _model;

    /// <summary>The windows beside this one.</summary>
    internal SideWindows Sides { get; }

    internal override MainWindow Main => this;

    /// <summary>The menu or the open page waits for the server (the pictures and the tests wait for them).</summary>
    internal override bool IsLoading => _menu.IsAsking || base.IsLoading;

    /// <summary>Something is typed that nobody saved, on a page of this window or of one beside it. Whatever ends MatBiz asks here first.</summary>
    internal bool HasUnsavedInput => Dialogs.AskTextDialog.Current is { HasInput: true } || HasOwnInput || Sides.Open.Any(side => side.HasOwnInput);

    /// <summary>Somebody is in the middle of something an update by itself must wait for: input that nobody saved, or the sign-in at a server. Nobody is asked about the latter.</summary>
    internal bool IsInUse => HasUnsavedInput || IsSigningIn;

    /// <summary>Somebody signs in at a server.</summary>
    internal bool IsSigningIn => Current.Page is ISignInPage { IsInUse: true };

    /// <summary>What was not printed (tests).</summary>
    internal Controls.PrintFailureBar PrintFailureBar => PrintFailures;

    private protected override (Grid Root, Control[] Parts) Frame => (Root, [Body, Company]);

    private protected override bool GoesBackByEsc => Current.Page != _today;

    /// <summary>The same in every window: an update ends them all (<see cref="PageWindow.HoldAlone"/>).</summary>
    internal IDisposable HoldForUpdate()
    {
        List<IDisposable> held = [HoldAlone(), .. Sides.Open.Select(side => side.HoldAlone())];
        return new Release(() => held.ForEach(one => one.Dispose()));
    }

    /// <summary>The company in the middle of the title bar.</summary>
    public Controls.CompanySwitch CompanySwitch => Company;

    /// <summary>The state of the connection at the foot of the menu.</summary>
    public Controls.SyncStateRows SyncState => _syncState;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        TrayBehavior.ApplyDock(windowShown: true, comesForward: true);
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        Sides.ShowAgain();
    }

    internal override void BringForward() => ShowFromTray();

    // ---------------------------------------------------------------------------------------------------------------- pages

    /// <summary>
    /// Opens the page of an entry of the menu (<see cref="NavKeys"/>, or the key of a module's entry): the one of this client, or the server's in the browser. A key the menu does not have changes
    /// nothing: the module is off, or the person may not use it.
    /// </summary>
    public override void Show(string key)
    {
        switch (key)
        {
            case NavKeys.Today:
                Go(new Place(key, _today, null));
                break;
            case NavKeys.Connections:
                Go(new Place(key, _connections.Value, null));
                break;
            case NavKeys.Outbox:
                Go(new Place(key, _outbox.Value, null));
                break;
            case NavKeys.Settings:
                Go(new Place(key, _settings.Value, null));
                break;
            case NavKeys.About:
                Go(new Place(key, _about.Value, null));
                break;
            default:
                if (Model.Find(key) is { } entry)
                {
                    Open(entry);
                }

                break;
        }
    }

    public void ShowToday() => Show(NavKeys.Today);

    public void ShowConnections() => Show(NavKeys.Connections);

    /// <summary>The drafts that wait for the server; with an <paramref name="entry"/> in conflict both versions of it. "Zurück" leads to the page before, also to a form with input.</summary>
    public override void ShowOutbox(Guid? entry = null) => GoTo(new Place(NavKeys.Outbox, entry is { } known ? new DocumentComparePage(known) : _outbox.Value, null), isRemembered: true);

    /// <summary>The form of a connection; null connects a server.</summary>
    public override void ShowConnection(Guid? id) => Go(new Place(NavKeys.Connections, new ConnectionForm(id), null));

    /// <summary>Signs in at a server MatCloud knows: its address stands in the form, and the browser opens at once.</summary>
    public void SignInAt(string serverUrl)
    {
        var form = new ConnectionForm(null, serverUrl);
        Go(new Place(NavKeys.Connections, form, null));
        if (CurrentPage == form)
        {
            _ = form.SignInAsync();
        }
    }

    /// <summary>The page of the sign-in at MatCloud.</summary>
    public void ShowCloud() => Go(new Place(NavKeys.Connections, new CloudForm(), null));

    public void ShowSettings(string? tab = null)
    {
        Show(NavKeys.Settings);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout() => Show(NavKeys.About);

    /// <summary>The search with the keyboard in its field; nothing without a company, there is nothing to find then.</summary>
    public void ShowSearch() => Show(NavKeys.Search);

    /// <summary>"Heute" when there is no page to go back to.</summary>
    private protected override void ShowLast() => Display(new Place(NavKeys.Today, _today, null));

    private protected override void OnPlaceShown() => Sidebar.CurrentKey = Current.Key;

    private protected override void GoTo(Place place, bool isRemembered)
    {
        _left = null; // the person chose where to go
        base.GoTo(place, isRemembered);
    }

    private protected override void ShowPlaceBefore()
    {
        _left = null;
        base.ShowPlaceBefore();
    }

    /// <summary>The menu goes back to the page that stays.</summary>
    private protected override void OnStays() => Sidebar.Select(Sidebar.Find(Current.Key));

    private void Open(NavEntry entry)
    {
        if (entry.OpensInBrowser)
        {
            Sidebar.Select(Sidebar.Find(Current.Key)); // the page that is open stays the current one, and the menu stays where it is
            Browse(ShellService.WebUrlOf(entry));
            return;
        }

        Go(new Place(entry.Key, PageOf(entry), entry));
    }

    /// <summary>The page of an entry; it is made when it is opened for the first time and kept from then on.</summary>
    private Control PageOf(NavEntry entry)
    {
        if (entry.Key == NavKeys.Search)
        {
            return _search.Value;
        }

        if (!_pages.TryGetValue(entry.Key, out var page))
        {
            _pages[entry.Key] = page = PageRegistry.Find(entry.Key)!.Page();
        }

        return page;
    }

    /// <summary>Asks for the input that nobody saved in every window, one after the other (<see cref="PageWindow.LetOwnInputGoAsync"/>). False: the person keeps some, and looks at it.</summary>
    internal async Task<bool> LetInputGoAsync()
    {
        if ((Dialogs.AskTextDialog.Current is { HasInput: true } reason && !await reason.LetGoAsync()) || !await LetOwnInputGoAsync())
        {
            return false;
        }

        foreach (var side in Sides.Open.ToList())
        {
            if (!await side.LetOwnInputGoAsync())
            {
                return false;
            }
        }

        return !HasUnsavedInput || await LetInputGoAsync(); // typed in one window while the question of another stood
    }

    /// <summary>
    /// The questions before MatBiz ends: the input nobody saved (<see cref="LetInputGoAsync"/>), then what is still on its way to a printer, then the files somebody dropped onto a page. The second
    /// one waits for the printer and answers itself when the paper is out; when something was not printed, MatBiz stays and says so. These two stand over this window only: what somebody types or prints
    /// in another one meanwhile is asked for then, and nothing twice.
    /// </summary>
    internal async Task<bool> MayEndAsync()
    {
        var mayGo = new HashSet<PrintTask>(ReferenceEqualityComparer.Instance);
        var mayStopSending = false;
        do
        {
            if (!await LetInputGoAsync())
            {
                return false;
            }

            if (IsAsked)
            {
                return PrintQueue.Jobs.Count == 0 && !InboxFolderService.IsSending;
            }

            IsAsked = true;
            try
            {
                if (!await MayEndPrintingAsync() || !await MayEndSendingAsync())
                {
                    return false;
                }
            }
            finally
            {
                IsAsked = false;
            }
        }
        while (HasUnsavedInput || (InboxFolderService.IsSending && !mayStopSending) || PrintQueue.Jobs.Any(job => !mayGo.Contains(job)));

        return true;

        async Task<bool> MayEndSendingAsync()
        {
            if (mayStopSending || !InboxFolderService.IsSending)
            {
                return true; // nothing to stop is no yes: files may be dropped while another question stands
            }

            return mayStopSending = await Dialogs.ConfirmDialog.AskAsync(this, T("Es werden noch Dateien hochgeladen", "Files are still uploading"),
                T("Was noch nicht oben ist, musst du später noch einmal herziehen.", "Drop again later what is not up yet."), T("Jetzt beenden", "End now"), isDestructive: true, icon: "x-circle");
        }

        async Task<bool> MayEndPrintingAsync()
        {
            var open = PrintQueue.Jobs.Where(job => !mayGo.Contains(job)).ToList();
            var count = open.Count;
            var mayEnd = count == 0 || await Dialogs.ConfirmDialog.AskAsync(this, count == 1 ? T("Noch 1 Beleg wird gedruckt", "1 document is still printing") : F("Noch {0} Belege werden gedruckt", "{0} documents are still printing", count),
                T("MatBiz wartet darauf und endet dann von selbst.", "MatBiz waits for it and then ends by itself."), T("Jetzt beenden", "End now"), isDestructive: true, icon: "x-circle", answer: PrintedAsync());
            mayGo.UnionWith(open);
            return mayEnd;
        }

        static async Task<bool> PrintedAsync()
        {
            var faults = PrintQueue.Faults;
            await PrintQueue.SettledAsync();
            return PrintQueue.Faults == faults;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- the menu of the open company

    private async Task LoadMenuAsync(CancellationToken ct)
    {
        if (Session.Company is null)
        {
            return;
        }

        var answer = await ShellService.MenuAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (answer.State is AnswerState.Here or AnswerState.Missing)
        {
            BuildMenu();
            Follow(isKnown: true);
        }
        else if (answer.State == AnswerState.NotReached && _left is not null && ShellService.LastMenu() is not null)
        {
            Follow(isKnown: true); // nobody knows better now than the menu of the last time
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (!ReferenceEquals(_client, Session.Client))
        {
            // the pages of the company before hold its records: every one is made anew. Only a form with input that nobody saved stays; it knows where it belongs
            _client = Session.Client;
            _pages.Clear();
            Forget(place => place.Entry is not null && place.Page is not SearchPage && !HasInput(place));
            if (Current is { Entry: { } open, Page: not SearchPage } && !HasInput(Current))
            {
                _left = open;
            }
        }

        var kept = Sides.FollowCompany();
        BuildMenu();
        Follow(isKnown: false); // the menu that stands there is the one of the last time: the new one is on its way
        TakeOver(kept);
    });

    /// <summary>
    /// What was typed in a window that closed with its company goes on here, as a form of this window does: it stays until it is saved or let go. The person sees it, also when this window was hidden.
    /// A sign-in that is running stays open: "Zurück" leads to what was typed.
    /// </summary>
    private void TakeOver(IReadOnlyList<Place> kept)
    {
        foreach (var place in kept)
        {
            Remember(place);
        }

        if (kept.Count == 0 || IsSigningIn)
        {
            return;
        }

        if (!HasInput(Current))
        {
            Forget(place => place == kept[^1]);
            GoTo(kept[^1], isRemembered: true);
        }

        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            BringForward();
        }
    }

    /// <summary>The counts of the client's own pages come from the cache.</summary>
    private void OnCacheChanged(object? sender, CacheChangedEventArgs e) => Ui.Post(ShowCounts);

    /// <summary>
    /// The menu of now: the server's, or the one of the modules. It is drawn again only when an entry is another one, else the counts change in their places.
    /// </summary>
    private void BuildMenu()
    {
        _model = NavModel.Build(Session.Me, ShellService.LastMenu(), PageRegistry.Has);
        var model = Controls.NavViews.Of(Counted(Model));
        var drawn = string.Join('\n', model.Sections.SelectMany(section => section.Items.Select(entry => $"{section.Title}|{entry.Key}|{entry.Icon}|{entry.Label}|{Model.Find(entry.Key)?.OpensInBrowser}")));
        if (drawn != _drawnMenu)
        {
            _drawnMenu = drawn;
            Sidebar.Model = model;
            foreach (var entry in Model.Entries.Where(entry => entry.OpensInBrowser))
            {
                if (Sidebar.Find(entry.Key) is { } item)
                {
                    Controls.NavViews.MarkExternal(item);
                }
            }

            _today.OnMenuChanged();
        }
        else
        {
            ShowCounts();
        }
    }

    private void ShowCounts()
    {
        foreach (var entry in Controls.NavViews.Of(Counted(Model)).Sections.SelectMany(section => section.Items))
        {
            Sidebar.SetBadge(entry.Key, entry.Badge, entry.BadgeTone, entry.BadgeName);
        }
    }

    /// <summary>A count of a page of this client takes the place of the server's.</summary>
    private static NavModel Counted(NavModel model) => new(
        [.. model.Top.Select(CountOf)],
        [.. model.Groups.Select(group => group with { Items = [.. group.Items.Select(CountOf)] })]);

    private static NavEntry CountOf(NavEntry entry)
    {
        if (PageRegistry.Find(entry.Key) is not { Badge: { } own } registered)
        {
            return entry;
        }

        var count = own();
        return entry with { Badge = () => count, BadgeTone = registered.Tone, BadgeName = count is { } number ? registered.BadgeName?.Invoke(number) : null };
    }

    /// <summary>
    /// The open page follows the menu. Another company: its own page of the same entry. An entry that is gone (its module is off, the person may not use it any more, the company is gone): "Heute", with
    /// a sentence. <paramref name="isKnown"/>: the menu is an answer of the server, or the last one of a server that does not answer; before that an entry may only be missing because it is not known yet, and "Heute" waits for it.
    /// </summary>
    private void Follow(bool isKnown)
    {
        if (isKnown)
        {
            Sides.FollowMenu();
        }

        if ((_left ?? Current.Entry) is not { } entry || (_left is null && IsThere(Current)))
        {
            return;
        }

        if (_left is not null && Model.Find(entry.Key) is { OpensInBrowser: false } there)
        {
            _left = null;
            Display(new Place(there.Key, PageOf(there), there));
        }
        else if (isKnown || !Session.HasModule(entry.ModuleId))
        {
            _left = null;
            _pages.Remove(entry.Key);
            Forget(place => !IsThere(place));
            Display(new Place(NavKeys.Today, _today, null));
            if (Session.Company is { } company)
            {
                // whether the module is off or a right is missing, only the server knows
                _today.Tell(F("„{0}“ steht dir in {1} nicht zur Verfügung.", "“{0}” is not available to you in {1}.", entry.Label, company.Name));
            }
        }
        else if (_left is not null)
        {
            Display(new Place(NavKeys.Today, _today, null));
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- closing, keys, updates

    /// <summary>The X, Alt+F4 and Cmd+W: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else MatBiz ends.</summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            Quit();
            return;
        }

        Hide();
        ApplyDock();
    }

    /// <summary>macOS: MatBiz stays in the Dock as long as one of its windows is open.</summary>
    internal void ApplyDock() => TrayBehavior.ApplyDock(windowShown: IsVisible || Sides.Open.Any(side => side.IsVisible));

    /// <summary>MatBiz ends in a moment: every window goes, and all of them come back with <see cref="ShowFromTray"/>.</summary>
    internal void HideAll()
    {
        Hide();
        Sides.Hide();
    }

    /// <summary>"Beenden" of the tray and of the menu of macOS (⌘Q), also from a window that is hidden: MatBiz ends, once every input that nobody saved may go and nothing is being printed.</summary>
    public async void Quit()
    {
        if (await MayEndAsync())
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>"Jetzt neu starten" of the settings, with the same question.</summary>
    public async void Restart()
    {
        if (await MayEndAsync())
        {
            RestartRequested?.Invoke(this, EventArgs.Empty);
        }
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

    private protected override bool Run(ShellCommand command)
    {
        switch (command)
        {
            case ShellCommand.Today:
                ShowToday();
                return true;
            case ShellCommand.Search:
                ShowSearch();
                return true;
            case ShellCommand.Settings:
                ShowSettings();
                return true;
            case ShellCommand.FoldMenu:
                ToggleSidebar();
                return true;
            case ShellCommand.CloseWindow:
                Close();
                return true;
            default:
                return base.Run(command);
        }
    }

    private void OnUpdateChecked(object? sender, UpdateCheckResult result) => Ui.Post(ShowWaitingUpdate);

    private void ShowWaitingUpdate() =>
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
}
