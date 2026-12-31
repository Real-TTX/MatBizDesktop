using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Pages;

namespace MatBiz;

/// <summary>A page a window shows, and the entry of the menu it belongs to (null: one of the window itself).</summary>
internal sealed record Place(string Key, Control Page, NavEntry? Entry);

/// <summary>One record, by its kind (<c>documents.invoice</c>) and its id: what no two windows change at the same time.</summary>
internal sealed record PageSubject(string Type, Guid Id);

/// <summary>A page about one record, or about a part of it (a line of a document, an address).</summary>
internal interface IShowsRecord
{
    /// <summary>The record; null: a new one that nobody saved yet.</summary>
    PageSubject? Subject { get; }

    /// <summary>The page is the one of the record itself, which can stand in a window of its own.</summary>
    bool IsWholeRecord { get; }
}

/// <summary>
/// A window with pages: the main window with its menu, and the ones beside it (<see cref="SideWindow"/>). What both do alike stands here: the page that is open and the ones "Zurück" leads to, the
/// question before input that nobody saved goes, the scanner, Enter that is held down, and the keys. The session, the cache and the sync are the same for all of them.
/// </summary>
public abstract class PageWindow : MatWindow
{
    /// <summary>So many pages "Zurück" knows.</summary>
    private const int LongestHistory = 50;

    private readonly List<Place> _history = [];
    private readonly Platform.ScanInput _scanner;
    private ContentControl _host = null!;
    private Place _place = null!;
    private bool _isAsked; // whether what was typed may go
    private NavigationMethod? _askedFrom; // the keyboard was in the page before the question took it
    private Control? _installing; // stands over the window while an update is started
    private bool _isEnterHeld;
    private static bool _isCloseHeld; // in every window: the key that closed one goes on repeating in the next
    private bool _isClosed;

    /// <summary>Released it counts again, wherever that is: the key may have opened a question, and then the dialog gets it.</summary>
    static PageWindow() => KeyUpEvent.AddClassHandler<TopLevel>((_, _) => _isCloseHeld = false, RoutingStrategies.Tunnel, handledEventsToo: true);

    private protected PageWindow()
    {
        UseOwnTitleBar();
        _scanner = new Platform.ScanInput(this, () => ScanPage, OnScanned, Scans.MeaningOf);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            _isEnterHeld &= e.Key != Key.Enter;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) =>
        {
            _isEnterHeld = false; // it is released in another window
            _scanner.Leave();
        };
        // Esc last: an open list or menu closes first
        AddHandler(KeyDownEvent, OnKeyDownLast, RoutingStrategies.Bubble);
        SettingsService.Changed += OnSettingsChanged;
        Closed += (_, _) =>
        {
            _isClosed = true;
            SettingsService.Changed -= OnSettingsChanged;
        };
    }

    /// <summary>The main window: this one, or the one it stands beside.</summary>
    internal abstract MainWindow Main { get; }

    /// <summary>The menu of the open company as data: which pages there are and which of them open in the browser.</summary>
    public abstract NavModel Model { get; }

    /// <summary>The key of the entry the open page belongs to.</summary>
    public string CurrentKey => _place.Key;

    public object? CurrentPage => _host.Content;

    /// <summary>"Zurück" leads to a page of this window.</summary>
    internal bool CanGoBack => _history.Exists(place => place.Page != _place.Page && IsThere(place));

    /// <summary>What the window shows, or holds with input that nobody saved: the records no other window may change meanwhile. A page that only waits behind "Zurück" holds nothing.</summary>
    internal IEnumerable<PageSubject> Held => _isClosed ? [] : _history.Where(HasInput).Append(_place).Select(SubjectOf).OfType<PageSubject>();

    /// <summary>The page of the window waits for the server (the pictures and the tests wait for it).</summary>
    internal virtual bool IsLoading => _place.Page is TodayPage { IsLoading: true } or SearchPage { IsLoading: true } or FormPage { IsLoading: true } or DocumentListPage { IsLoading: true } or OutboxPage { IsLoading: true } or DocumentComparePage { IsLoading: true } or ReportsPage { IsLoading: true } or ReportViewPage { IsLoading: true };

    /// <summary>Something is typed in this window that nobody saved, on the open page or on one "Zurück" leads to.</summary>
    internal bool HasOwnInput => PlaceWithInput is not null;

    /// <summary>
    /// The page that takes a scan; null: the letters of a scanner are letters like any others there. The window's own pages have fields for addresses and names and nothing to scan, "Heute" and the
    /// pages of the modules have.
    /// </summary>
    private object? ScanPage => _installing is null && Session.Company is not null && (_place.Entry is not null || _place.Page is TodayPage) ? _place.Page : null;

    private Place? PlaceWithInput => _isClosed ? null : HasInput(_place) ? _place : _history.FindLast(HasInput);

    private protected Place Current => _place;

    /// <summary>The grid of the window, and what in it takes no input while an update starts.</summary>
    private protected abstract (Grid Root, Control[] Parts) Frame { get; }

    /// <summary>The window as it begins. Called once, when it has its host.</summary>
    private protected void Begin(ContentControl host, Place first)
    {
        (_host, _place) = (host, first);
        Display(first);
    }

    // ---------------------------------------------------------------------------------------------------------------- pages

    /// <summary>Opens the page of an entry of the menu (<see cref="NavKeys"/>, or the key of a module's entry).</summary>
    public abstract void Show(string key);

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
        ArgumentNullException.ThrowIfNull(href);
        if (href.Split('/') is ["", "Open", var type, var id] && Guid.TryParse(id, out var record))
        {
            OpenRecord(Uri.UnescapeDataString(type), record);
        }
        else if (Model.EntryOf(href) is { OpensInBrowser: false } entry && ReportPages.TryOpen(entry.Key, href, out var page))
        {
            if (page is null)
            {
                Show(entry.Key);
            }
            else
            {
                Show(entry.Key, page);
            }
        }
        else
        {
            Browse(ShellService.WebUrlOf(href));
        }
    }

    /// <summary>The drafts that wait for the server; with an <paramref name="entry"/> in conflict both versions of it. They belong to the main window.</summary>
    public abstract void ShowOutbox(Guid? entry = null);

    /// <summary>The form of a connection, in the main window; null connects a server.</summary>
    public abstract void ShowConnection(Guid? id);

    /// <summary>Back to the page before this one. A form with input that nobody saved asks first.</summary>
    public void GoBack() => Leave(_ => ShowPlaceBefore());

    /// <summary>Shows the window in front of the others, also when it was minimised or hidden.</summary>
    internal virtual void BringForward() => BringToFront();

    internal static void Browse(string? address)
    {
        if (address is not null)
        {
            Ui.OpenExternal(address);
        }
    }

    /// <summary>There is no page left to go back to.</summary>
    private protected abstract void ShowLast();

    /// <summary>Another page is open, or the same one of another entry.</summary>
    private protected virtual void OnPlaceShown()
    {
    }

    /// <summary>The person stays on the page they were about to leave.</summary>
    private protected virtual void OnStays()
    {
    }

    private protected virtual void ShowPlaceBefore()
    {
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

        ShowLast();
    }

    /// <summary>The page the person chose in the menu or by a key. A form whose input they let go is no place to come back to.</summary>
    private protected void Go(Place place)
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
        _askedFrom = _host.FocusWithin();
        var asked = _place;
        try
        {
            if (!await FormPage.AskToDiscardAsync(this))
            {
                OnStays();
                _askedFrom = null;
                return;
            }
        }
        finally
        {
            _isAsked = false;
        }

        if (_place == asked && !_isClosed)
        {
            go(true);
        }
    }

    /// <summary>A question of this window stands already; the next one waits for it.</summary>
    private protected bool IsAsked
    {
        get => _isAsked;
        set => _isAsked = value;
    }

    /// <summary>
    /// Asks for every form of this window with input that nobody saved, one after the other, each one on the screen while its question stands. True: there is none, or the person let them all go, and
    /// is where they were. False: they keep one and look at it, or a question stands there already.
    /// </summary>
    internal async Task<bool> LetOwnInputGoAsync()
    {
        var from = _place;
        while (PlaceWithInput is { } waiting)
        {
            if (!IsVisible || WindowState == WindowState.Minimized || !IsActive)
            {
                BringForward();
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

    private protected static bool HasInput(Place place) => place.Page is IKeepsInput { HasUnsavedInput: true };

    private protected static PageSubject? SubjectOf(Place place) => (place.Page as IShowsRecord)?.Subject;

    private protected virtual bool IsThere(Place place) => place.Entry is null || HasInput(place) || Model.Find(place.Key) is { OpensInBrowser: false };

    private protected virtual void GoTo(Place place, bool isRemembered)
    {
        if (_place.Page != place.Page && isRemembered && _place.Page is not ISignInPage) // a sign-in that was left is no place to come back to
        {
            Remember(_place);
        }

        Display(place);
        if (place.Page is SearchPage search)
        {
            Dispatcher.UIThread.Post(search.FocusField, DispatcherPriority.Loaded); // once it is laid out
        }
    }

    private protected void Remember(Place place)
    {
        _history.Add(place);
        if (_history.Count > LongestHistory && _history.FindIndex(old => !HasInput(old)) is >= 0 and var oldest)
        {
            _history.RemoveAt(oldest); // what somebody typed stays, however long ago
        }
    }

    private protected void Forget(Predicate<Place> which) => _history.RemoveAll(which);

    private protected void Display(Place place)
    {
        _place = place;
        Main?.Sides.FollowHolders(); // before the page is shown: it asks whether it can be changed here
        OnPlaceShown();
        if (_host.Content == place.Page)
        {
            return;
        }

        var focus = _host.FocusWithin() ?? _askedFrom;
        _askedFrom = null;
        _host.Content = place.Page;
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
                if (_host.Content == page && FocusManager?.GetFocusedElement() is null or TopLevel)
                {
                    next.TakeFocus(method);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- several windows

    /// <summary>The window shows this record or a part of it, or holds input for it behind "Zurück".</summary>
    internal bool Holds(PageSubject subject) => Held.Contains(subject);

    /// <summary>Something about this record is typed in this window that nobody saved.</summary>
    internal bool HasInputFor(PageSubject subject) => !_isClosed && _history.Append(_place).Any(place => HasInput(place) && SubjectOf(place) == subject);

    /// <summary>The window is a new one: the keyboard goes into its page once that is laid out, back to <paramref name="before"/> when the page brought that along, unless it is in the page by then.</summary>
    internal void FocusPage(NavigationMethod method, Control? before) => Dispatcher.UIThread.Post(() =>
    {
        if (_isClosed || _host.Content is not Control page || (FocusManager?.GetFocusedElement() is Visual focused && page.IsVisualAncestorOf(focused)))
        {
            return;
        }

        if (before is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && page.IsVisualAncestorOf(before))
        {
            before.Focus(method);
        }
        else
        {
            (page as ITakesFocus)?.TakeFocus(method);
        }
    }, DispatcherPriority.Loaded);

    /// <summary>Goes to the page that holds the record (<see cref="Holds"/>) and shows the window in front.</summary>
    internal void ShowHeld(PageSubject subject)
    {
        if (SubjectOf(_place) != subject && !_isAsked && _history.FindLast(place => HasInput(place) && SubjectOf(place) == subject) is { } waiting)
        {
            _history.Remove(waiting);
            GoTo(waiting, isRemembered: true);
        }

        BringForward();
    }

    /// <summary>
    /// Takes the open page out of this window, with all that is typed in it, for a window of its own: the page before it is shown here. Null: the page is none of a record, or the only one of the window.
    /// </summary>
    internal Place? TakeRecordOut()
    {
        var place = _place;
        if (_isAsked || place.Page is not IShowsRecord { IsWholeRecord: true, Subject: not null } || (this is not MainWindow && !CanGoBack))
        {
            return null;
        }

        _history.RemoveAll(old => old.Page == place.Page);
        ShowPlaceBefore();
        return _host.Content == place.Page ? null : place;
    }

    /// <summary>The pages with input that nobody saved, for the main window: this one closes and asks nobody.</summary>
    private protected IReadOnlyList<Place> TakeInputOut()
    {
        List<Place> kept = [.. _history.Where(HasInput)];
        if (HasInput(_place) && !kept.Exists(place => place.Page == _place.Page))
        {
            kept.Add(_place);
        }

        _history.Clear();
        _host.Content = null; // a page stands in one window only
        return kept;
    }

    // ---------------------------------------------------------------------------------------------------------------- keys, scans, updates

    /// <summary>
    /// The installation of an update starts, which can take many seconds and ends MatBiz: nobody types anything any more that would be lost then. Disposed when it did not start: the window goes on
    /// where it was.
    /// </summary>
    internal IDisposable HoldAlone()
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
        var (root, parts) = Frame;
        root.Children.Add(_installing = held);
        Switch(false);
        return new Release(() =>
        {
            root.Children.Remove(held);
            _installing = null;
            Switch(true);
            if (method is { } how)
            {
                focused!.Focus(how);
            }
        });

        void Switch(bool isEnabled)
        {
            foreach (var part in parts)
            {
                part.IsEnabled = isEnabled;
            }
        }
    }

    private protected sealed class Release(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    /// <summary>Does what a key stands for; false: nothing here, the key goes on.</summary>
    private protected virtual bool Run(ShellCommand command)
    {
        switch (command)
        {
            case ShellCommand.Back:
                GoBack();
                return true;
            case ShellCommand.NewWindow:
                Main.Sides.OpenFrom(this);
                return true;
            default:
                return false;
        }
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

        var command = Shortcuts.Of(e.Key, e.PhysicalKey, e.KeyModifiers, OperatingSystem.IsMacOS());
        if (command == ShellCommand.CloseWindow && _isCloseHeld)
        {
            e.Handled = true; // held down it closes one window, not all of them
            return;
        }

        _isCloseHeld = command == ShellCommand.CloseWindow;
        if (command != ShellCommand.None && Run(command))
        {
            e.Handled = true;
        }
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

    /// <summary>Esc goes back where there is something to go back to.</summary>
    private protected abstract bool GoesBackByEsc { get; }

    private void OnKeyDownLast(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && OwnedWindows.Count == 0 && GoesBackByEsc)
        {
            e.Handled = true;
            GoBack();
        }
    }
}
