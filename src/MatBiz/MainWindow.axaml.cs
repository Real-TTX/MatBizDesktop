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
/// window. An entry this client has no page for opens in the browser. Closing it ends MatBiz, or only hides it while "Anwendung ins Tray minimieren" is on.
/// Keys: <see cref="Shortcuts"/>, and Esc back.
/// </summary>
public partial class MainWindow : MatWindow
{
    /// <summary>So many pages "Zurück" knows.</summary>
    private const int LongestHistory = 50;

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
    private readonly List<Place> _history = [];
    private Place _place;
    private NavEntry? _left; // its page was open when the company changed; the menu of the new one has not said yet whether it is there
    private bool _isAsked; // whether what was typed may go
    private NavigationMethod? _askedFrom; // the keyboard was in the page before the question took it
    private readonly Platform.ScanInput _scanner;
    private Control? _installing; // stands over the window while an update is started
    private bool _isEnterHeld;
    private object? _client; // the connection and company the pages belong to
    private string _drawnMenu = "";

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

        _place = new Place(NavKeys.Today, _today, null);
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.FoldShortcut = Shortcuts.Name("B");
        Sidebar.IsFolded = _syncState.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.Foot = _syncState;
        Sidebar.EntryInvoked += (_, key) => Show(key);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowSettings(SettingsPage.UpdatesTab);
        Sidebar.FoldChanged += (_, folded) =>
        {
            _syncState.IsFolded = folded;
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
        };
        _client = Session.Client;
        BuildMenu();
        Display(_place);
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

        _scanner = new Platform.ScanInput(this, () => ScanPage, OnScanned, Scans.MeaningOf);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => _isEnterHeld &= e.Key != Key.Enter, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) =>
        {
            _isEnterHeld = false; // it is released in another window
            _scanner.Leave();
        };
        // Esc last: an open list or menu closes first
        AddHandler(KeyDownEvent, OnKeyDownLast, RoutingStrategies.Bubble);
        UpdateCoordinator.Watch(this);
        UpdateCoordinator.Checked += OnUpdateChecked;
        Session.Changed += OnSessionChanged;
        Cache.Changed += OnCacheChanged;
        SettingsService.Changed += OnSettingsChanged;
        PrintFailures.Follow();
        Closed += (_, _) =>
        {
            SettingsService.Changed -= OnSettingsChanged;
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
    public NavModel Model { get; private set; } = NavModel.Build(null, null);

    /// <summary>The key of the entry the open page belongs to.</summary>
    public string CurrentKey => _place.Key;

    /// <summary>The menu or the open page waits for the server (the pictures and the tests wait for them).</summary>
    internal bool IsLoading => _menu.IsAsking || _place.Page is TodayPage { IsLoading: true } or SearchPage { IsLoading: true } or FormPage { IsLoading: true } or DocumentListPage { IsLoading: true } or OutboxPage { IsLoading: true } or DocumentComparePage { IsLoading: true };

    /// <summary>Something is typed that nobody saved, on the open page or on one "Zurück" leads to. Whatever ends MatBiz asks here first.</summary>
    internal bool HasUnsavedInput => PlaceWithInput is not null;

    /// <summary>Somebody is in the middle of something an update by itself must wait for: input that nobody saved, or the sign-in at a server. Nobody is asked about the latter.</summary>
    internal bool IsInUse => HasUnsavedInput || IsSigningIn;

    /// <summary>Somebody signs in at a server.</summary>
    internal bool IsSigningIn => _place.Page is ISignInPage { IsInUse: true };

    /// <summary>
    /// The page that takes a scan; null: the letters of a scanner are letters like any others there. The window's own pages have fields for addresses and names and nothing to scan, "Heute" and the
    /// pages of the modules have.
    /// </summary>
    private object? ScanPage => _installing is null && Session.Company is not null && (_place.Entry is not null || _place.Page is TodayPage) ? _place.Page : null;

    /// <summary>What was not printed (tests).</summary>
    internal Controls.PrintFailureBar PrintFailureBar => PrintFailures;

    private Place? PlaceWithInput => HasInput(_place) ? _place : _history.FindLast(HasInput);

    /// <summary>
    /// The installation of an update starts, which can take many seconds and ends MatBiz: nobody types anything any more that would be lost then. Disposed when it did not start: the window goes on
    /// where it was.
    /// </summary>
    internal IDisposable HoldForUpdate()
    {
        var focused = FocusManager?.GetFocusedElement() as Control;
        var method = focused?.FocusWithin();
        var sentence = new TextBlock { Text = T("Update wird installiert …", "Installing the update …"), VerticalAlignment = VerticalAlignment.Center };
        var held = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(24, 20),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { new Controls.Spinner { Width = 18, Height = 18 }, sentence } },
        }.Themed("MatCard");
        AutomationProperties.SetLiveSetting(sentence, AutomationLiveSetting.Polite);
        Grid.SetRow(held, 1);
        Root.Children.Add(_installing = held);
        Body.IsEnabled = Company.IsEnabled = false;
        return new Held(() =>
        {
            Root.Children.Remove(held);
            _installing = null;
            Body.IsEnabled = Company.IsEnabled = true;
            if (method is { } how)
            {
                focused!.Focus(how);
            }
        });
    }

    private sealed class Held(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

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

    /// <summary>
    /// Opens the page of an entry of the menu (<see cref="NavKeys"/>, or the key of a module's entry): the one of this client, or the server's in the browser. A key the menu does not have changes
    /// nothing: the module is off, or the person may not use it.
    /// </summary>
    public void Show(string key)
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

    /// <summary>Opens a page below an entry of the menu: the form or the view of one record. "Zurück" leads to the page before it, also to a form with input that nobody saved yet.</summary>
    public void Show(string key, Control page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (Model.Find(key) is { } entry)
        {
            GoTo(new Place(key, page, entry), isRemembered: true);
        }
    }

    /// <summary>Opens a record: its page in this client (<see cref="PageRegistry.RegisterRecord"/>), or the one of the server in the browser.</summary>
    public void OpenRecord(string type, Guid id)
    {
        if (PageRegistry.FindRecord(type) is { } record && Model.Find(record.Key) is not null)
        {
            Show(record.Key, record.Page(id));
        }
        else
        {
            Browse(ShellService.WebUrlOf(type, id));
        }
    }

    /// <summary>Opens what an address of the server stands for (a tile, a point): the page of this client, or the server's in the browser.</summary>
    public void OpenHref(string href)
    {
        if (href.Split('/') is ["", "Open", var type, var id] && Guid.TryParse(id, out var record))
        {
            OpenRecord(Uri.UnescapeDataString(type), record);
        }
        else if (Model.EntryOf(href) is { OpensInBrowser: false } entry)
        {
            Show(entry.Key);
        }
        else
        {
            Browse(ShellService.WebUrlOf(href));
        }
    }

    public void ShowToday() => Show(NavKeys.Today);

    public void ShowConnections() => Show(NavKeys.Connections);

    /// <summary>The drafts that wait for the server; with an <paramref name="entry"/> in conflict both versions of it. "Zurück" leads to the page before, also to a form with input.</summary>
    public void ShowOutbox(Guid? entry = null) => GoTo(new Place(NavKeys.Outbox, entry is { } known ? new DocumentComparePage(known) : _outbox.Value, null), isRemembered: true);

    /// <summary>The form of a connection; null connects a server.</summary>
    public void ShowConnection(Guid? id) => Go(new Place(NavKeys.Connections, new ConnectionForm(id), null));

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

    /// <summary>Back to the page before this one ("Heute" when there is none). A form with input that nobody saved asks first.</summary>
    public void GoBack() => Leave(_ => ShowPlaceBefore());

    private void ShowPlaceBefore()
    {
        _left = null;
        while (_history.Count > 0)
        {
            var place = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            if (place.Page != _place.Page && IsThere(place))
            {
                Display(place);
                return;
            }
        }

        Display(new Place(NavKeys.Today, _today, null));
    }

    private void Open(NavEntry entry)
    {
        if (entry.OpensInBrowser)
        {
            Sidebar.Select(Sidebar.Find(_place.Key)); // the page that is open stays the current one, and the menu stays where it is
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

    private static void Browse(string? address)
    {
        if (address is not null)
        {
            Ui.OpenExternal(address);
        }
    }

    /// <summary>The page the person chose in the menu or by a key. A form whose input they let go is no place to come back to.</summary>
    private void Go(Place place)
    {
        if (_place.Page != place.Page)
        {
            Leave(isDiscarded => GoTo(place, isRemembered: !isDiscarded));
        }
        else
        {
            GoTo(place, isRemembered: true);
        }
    }

    /// <summary>Leaves the open page: at once, or when the person says that what they typed may go.</summary>
    private async void Leave(Action<bool> go)
    {
        if (!HasInput(_place))
        {
            go(false);
            return;
        }

        if (_isAsked)
        {
            return;
        }

        _isAsked = true;
        _askedFrom = PageHost.FocusWithin();
        var asked = _place;
        try
        {
            if (!await FormPage.AskToDiscardAsync(this))
            {
                Sidebar.Select(Sidebar.Find(_place.Key)); // the menu goes back to the page that stays
                _askedFrom = null;
                return;
            }
        }
        finally
        {
            _isAsked = false;
        }

        if (_place == asked)
        {
            go(true);
        }
    }

    /// <summary>
    /// Asks for every form with input that nobody saved, one after the other, each one on the screen while its question stands. True: there is none, or the person let them all go, and is where they
    /// were. False: they keep one and look at it, or a question stands there already.
    /// </summary>
    internal async Task<bool> LetInputGoAsync()
    {
        var from = _place;
        while (PlaceWithInput is { } waiting)
        {
            if (!IsVisible || WindowState == WindowState.Minimized)
            {
                ShowFromTray();
            }

            if (_isAsked)
            {
                return false;
            }

            _isAsked = true;
            _history.RemoveAll(place => place.Page == waiting.Page);
            Display(waiting); // the person sees what the question is about
            try
            {
                if (!await FormPage.AskToDiscardAsync(this))
                {
                    return false;
                }
            }
            finally
            {
                _isAsked = false;
            }

            if (_place.Page != waiting.Page)
            {
                continue; // the company changed meanwhile, and the window with it
            }

            if (from.Page != waiting.Page)
            {
                Display(from);
            }
            else
            {
                ShowPlaceBefore();
                from = _place;
            }
        }

        return true;
    }

    /// <summary>
    /// The questions before MatBiz ends: the input nobody saved (<see cref="LetInputGoAsync"/>), then what is still on its way to a printer, then the files somebody dropped onto a page. The second
    /// one waits for the printer and answers itself when the paper is out; when something was not printed, MatBiz stays and says so.
    /// </summary>
    internal async Task<bool> MayEndAsync()
    {
        if (!await LetInputGoAsync())
        {
            return false;
        }

        if (_isAsked)
        {
            return PrintQueue.Jobs.Count == 0 && !InboxFolderService.IsSending;
        }

        _isAsked = true;
        try
        {
            return await MayEndPrintingAsync() && (!InboxFolderService.IsSending || await Dialogs.ConfirmDialog.AskAsync(this, T("Es werden noch Dateien hochgeladen", "Files are still uploading"),
                T("Was noch nicht oben ist, musst du später noch einmal herziehen.", "Drop again later what is not up yet."), T("Jetzt beenden", "End now"), isDestructive: true, icon: "x-circle"));
        }
        finally
        {
            _isAsked = false;
        }

        async Task<bool> MayEndPrintingAsync()
        {
            var count = PrintQueue.Jobs.Count;
            return count == 0 || await Dialogs.ConfirmDialog.AskAsync(this, count == 1 ? T("Noch 1 Beleg wird gedruckt", "1 document is still printing") : F("Noch {0} Belege werden gedruckt", "{0} documents are still printing", count),
                T("MatBiz wartet darauf und endet dann von selbst.", "MatBiz waits for it and then ends by itself."), T("Jetzt beenden", "End now"), isDestructive: true, icon: "x-circle", answer: PrintedAsync());
        }

        static async Task<bool> PrintedAsync()
        {
            var faults = PrintQueue.Faults;
            await PrintQueue.SettledAsync();
            return PrintQueue.Faults == faults;
        }
    }

    private static bool HasInput(Place place) => place.Page is IKeepsInput { HasUnsavedInput: true };

    private void GoTo(Place place, bool isRemembered)
    {
        _left = null; // the person chose where to go
        if (_place.Page != place.Page && isRemembered && _place.Page is not ISignInPage) // a sign-in that was left is no place to come back to
        {
            _history.Add(_place);
            if (_history.Count > LongestHistory && _history.FindIndex(old => !HasInput(old)) is >= 0 and var oldest)
            {
                _history.RemoveAt(oldest); // what somebody typed stays, however long ago
            }
        }

        Display(place);
        if (place.Page is SearchPage search)
        {
            Dispatcher.UIThread.Post(search.FocusField, DispatcherPriority.Loaded); // once it is laid out
        }
    }

    private void Display(Place place)
    {
        _place = place;
        Sidebar.CurrentKey = place.Key;
        if (PageHost.Content == place.Page)
        {
            return;
        }

        var focus = PageHost.FocusWithin() ?? _askedFrom;
        _askedFrom = null;
        PageHost.Content = place.Page;
        if (focus is { } method)
        {
            HandFocusOn(place.Page, method);
        }
    }

    /// <summary>The keyboard was in the page that went: it goes on in the one that came, once that is laid out, unless the person put it somewhere else by then. Else Tab would start at the top.</summary>
    private void HandFocusOn(Control page, NavigationMethod method)
    {
        if (page is ITakesFocus next)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (PageHost.Content == page && FocusManager?.GetFocusedElement() is null or TopLevel)
                {
                    next.TakeFocus(method);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- the menu of the open company

    /// <summary>A page the window shows, and the entry of the menu it belongs to (null: one of the window itself).</summary>
    private sealed record Place(string Key, Control Page, NavEntry? Entry);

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
            _history.RemoveAll(place => place.Entry is not null && place.Page is not SearchPage && !HasInput(place));
            if (_place is { Entry: { } open, Page: not SearchPage } && !HasInput(_place))
            {
                _left = open;
            }
        }

        BuildMenu();
        Follow(isKnown: false); // the menu that stands there is the one of the last time: the new one is on its way
    });

    /// <summary>The counts of the client's own pages come from the cache.</summary>
    private void OnCacheChanged(object? sender, CacheChangedEventArgs e) => Ui.Post(ShowCounts);

    /// <summary>
    /// The menu of now: the server's, or the one of the modules. It is drawn again only when an entry is another one, else the counts change in their places.
    /// </summary>
    private void BuildMenu()
    {
        Model = NavModel.Build(Session.Me, ShellService.LastMenu(), PageRegistry.Has);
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

    private bool IsThere(Place place) => place.Entry is null || HasInput(place) || Model.Find(place.Key) is { OpensInBrowser: false };

    /// <summary>
    /// The open page follows the menu. Another company: its own page of the same entry. An entry that is gone (its module is off, the person may not use it any more, the company is gone): "Heute", with
    /// a sentence. <paramref name="isKnown"/>: the menu is an answer of the server, or the last one of a server that does not answer; before that an entry may only be missing because it is not known yet, and "Heute" waits for it.
    /// </summary>
    private void Follow(bool isKnown)
    {
        if ((_left ?? _place.Entry) is not { } entry || (_left is null && IsThere(_place)))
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
            _history.RemoveAll(place => !IsThere(place));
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
        TrayBehavior.ApplyDock(windowShown: false);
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

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(_scanner.Configure);

    private void OnScanned(object page, string code)
    {
        if (page is IScanTarget target)
        {
            target.TakeScan(code);
        }
        else
        {
            Scans.Open(this, page, code);
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_installing is not null || _scanner.TakesKey(e) || IsHeldEnter(e))
        {
            e.Handled = true;
            return;
        }

        switch (Shortcuts.Of(e.Key, e.PhysicalKey, e.KeyModifiers, OperatingSystem.IsMacOS()))
        {
            case ShellCommand.Today:
                ShowToday();
                break;
            case ShellCommand.Search:
                ShowSearch();
                break;
            case ShellCommand.Settings:
                ShowSettings();
                break;
            case ShellCommand.FoldMenu:
                ToggleSidebar();
                break;
            case ShellCommand.Back:
                GoBack();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>
    /// Enter that is held down is one press: the keyboard repeats it, and a button clicks every time, also the one that has the focus by then (the next point of "Heute"). A text of several lines
    /// takes them all.
    /// </summary>
    private bool IsHeldEnter(KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None)
        {
            return false;
        }

        var isHeld = _isEnterHeld && e.Source is not TextBox { AcceptsReturn: true };
        _isEnterHeld = true;
        return isHeld;
    }

    private void OnKeyDownLast(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && OwnedWindows.Count == 0 && _place.Page != _today)
        {
            e.Handled = true;
            GoBack();
        }
    }

    private void OnUpdateChecked(object? sender, UpdateCheckResult result) => Ui.Post(ShowWaitingUpdate);

    private void ShowWaitingUpdate() =>
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
}
