using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MatDesktop;
using MatBiz.Core.Business;

namespace MatBiz;

/// <summary>
/// The windows beside the main one. One record or list opens at most one of them: a second call brings it to the front. They close with their company; what nobody saved in them goes on in the main
/// window. And who may change a record: the window that opened it first, as long as it shows it or holds input for it; every other one only reads it meanwhile (<see cref="HolderOf"/>).
/// </summary>
internal sealed class SideWindows(MainWindow main)
{
    /// <summary>A further window of a kind stands so many pixels below and beside the one before.</summary>
    private const int Step = 32;

    private readonly List<SideWindow> _open = [];
    private readonly Dictionary<PageSubject, PageWindow> _holders = [];
    private List<SideWindow> _hidden = [];
    private bool _isHandingOver; // a page is between two windows: what it held is given to nobody else

    /// <summary>Another window may change a record now.</summary>
    public event EventHandler? HoldersChanged;

    /// <summary>A window came, went or is called otherwise.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<SideWindow> Open => _open;

    private IEnumerable<PageWindow> All => _open.Prepend<PageWindow>(main);

    /// <summary>"In neuem Fenster öffnen" for a record: its window, or the one where it is open already. A record this client has no page for opens in the browser, as everywhere.</summary>
    public void OpenRecord(string type, Guid id, NavigationMethod method = NavigationMethod.Pointer)
    {
        var subject = new PageSubject(type, id);
        if (All.FirstOrDefault(window => window.Holds(subject)) is { } known)
        {
            known.ShowHeld(subject);
        }
        else if (PageRegistry.FindRecord(type) is { } record && main.Model.Find(record.Key) is { } entry)
        {
            Show(new Place(record.Key, record.Page(id), entry), method);
        }
        else
        {
            main.OpenRecord(type, id);
        }
    }

    /// <summary>The same for the page of an entry of the menu.</summary>
    public void OpenList(string key, NavigationMethod method = NavigationMethod.Pointer)
    {
        if (_open.Find(window => window.RootKey == key) is { } known)
        {
            known.BringForward();
        }
        else if (HasWindow(key) && main.Model.Find(key) is { } entry)
        {
            Show(new Place(key, PageRegistry.Find(key)!.Page(), entry), method);
        }
    }

    /// <summary>The entry has a page of this client that can stand in a window of its own.</summary>
    public bool HasWindow(string key) => PageRegistry.Has(key) && main.Model.Find(key) is { OpensInBrowser: false };

    /// <summary>
    /// The key for a new window: in a list the chosen record while the keyboard is in the rows, else the list; the form of a record moves into its window with all that is typed in it. Nothing for any
    /// other page.
    /// </summary>
    public void OpenFrom(PageWindow window)
    {
        if (window.CurrentPage is IListsRecords { ChosenWithKeyboard: { } chosen })
        {
            OpenRecord(chosen.Type, chosen.Id, NavigationMethod.Tab);
        }
        else if (window.CurrentPage is IShowsRecord { Subject: var subject })
        {
            if (HolderOf(subject, window) is { } holder)
            {
                holder.ShowHeld(subject!); // it stands in a window already
            }
            else if (subject is not null)
            {
                Move(window, subject);
            }
        }
        else if (window is MainWindow)
        {
            OpenList(window.CurrentKey, NavigationMethod.Tab);
        }
    }

    /// <summary>Shows a record where it stands already, else in the main window (a notice that was clicked).</summary>
    public void Show(string type, Guid id)
    {
        var subject = new PageSubject(type, id);
        if (_open.Find(window => window.Holds(subject)) is { } known)
        {
            known.ShowHeld(subject);
        }
        else
        {
            main.OpenRecord(type, id);
        }
    }

    /// <summary>The page of a record goes into a window of its own, and what it holds goes with it, also when another window waits for that.</summary>
    private void Move(PageWindow from, PageSubject subject)
    {
        var focused = from.FocusManager?.GetFocusedElement() as Control;
        SideWindow window;
        _isHandingOver = true;
        try
        {
            if (from.TakeRecordOut() is not { } place)
            {
                return;
            }

            window = new SideWindow(main, place);
            _open.Add(window);
            _holders[subject] = from.HasInputFor(subject) ? from : window; // what is typed in another page of it keeps the record there
        }
        finally
        {
            _isHandingOver = false;
        }

        Begin(window, NavigationMethod.Tab, focused);
        HoldersChanged?.Invoke(this, EventArgs.Empty); // the page that came up in the old window looked before the record had its new holder
    }

    private void Show(Place place, NavigationMethod method)
    {
        var window = new SideWindow(main, place);
        _open.Add(window);
        Begin(window, method, null);
    }

    /// <summary>The window comes up, and the keyboard is in its page: in the field where it was before, or in the first one.</summary>
    private void Begin(SideWindow window, NavigationMethod method, Control? focused)
    {
        if (window.WindowState == WindowState.Normal)
        {
            window.Position = FreePlace(window.Position, new Size(window.Width, window.Height), window.ScreenAreas(), [.. _open.Where(other => other != window).Select(other => other.Position)]);
        }

        window.Closed += (_, _) =>
        {
            _open.Remove(window);
            _hidden.Remove(window);
            FollowHolders();
            main.ApplyDock();
            Say();
        };
        window.Show();
        window.BringForward();
        window.FocusPage(method, focused);
        FollowHolders();
        main.ApplyDock();
        Say();
    }

    /// <summary>A window does not lie exactly on another one: it stands a few steps further, and where the screen ends there, at the first free place from its corner. One without room anywhere stays.</summary>
    internal static PixelPoint FreePlace(PixelPoint wanted, Size size, IReadOnlyList<MatScreenArea> screens, IReadOnlyCollection<PixelPoint> taken)
    {
        if (!taken.Contains(wanted) || screens.Count == 0)
        {
            return wanted;
        }

        for (var place = wanted; Fits(place); place += new PixelVector(Step, Step))
        {
            if (!taken.Contains(place))
            {
                return place;
            }
        }

        var screen = screens.FirstOrDefault(area => wanted.X < area.Right && wanted.Y < area.Bottom && wanted.X >= area.X - Edge(area) && wanted.Y >= area.Y - Edge(area), screens[0]);
        for (var y = screen.Y; Fits(new PixelPoint(screen.X, y)); y += Step)
        {
            for (var x = screen.X; Fits(new PixelPoint(x, y)); x += Step)
            {
                if (!taken.Contains(new PixelPoint(x, y)))
                {
                    return new PixelPoint(x, y);
                }
            }
        }

        return wanted;

        bool Fits(PixelPoint place) => MatWindowPlacement.IsVisible(place.X, place.Y, size.Width, size.Height, screens); // as a remembered window: its invisible frame may lie outside

        static double Edge(MatScreenArea area) => MatWindowPlacement.Tolerance * area.Scaling;
    }

    // ---------------------------------------------------------------------------------------------------------------- who may change a record

    /// <summary>The other window that may change the record now; null: <paramref name="window"/> may itself.</summary>
    public PageWindow? HolderOf(PageSubject? subject, PageWindow window)
    {
        if (subject is null)
        {
            return null;
        }

        FollowHolders();
        return _holders.TryGetValue(subject, out var holder) && holder != window ? holder : null;
    }

    /// <summary>Looks what every window shows now. Whoever holds a record keeps it as long as they show it.</summary>
    public void FollowHolders()
    {
        if (_isHandingOver)
        {
            return;
        }

        var hasChanged = false;
        foreach (var (subject, holder) in _holders.ToList())
        {
            if (!(holder == main || _open.Contains(holder)) || !holder.Holds(subject))
            {
                _holders.Remove(subject);
                hasChanged = true;
            }
        }

        foreach (var window in All)
        {
            foreach (var subject in window.Held)
            {
                hasChanged |= _holders.TryAdd(subject, window);
            }
        }

        if (hasChanged)
        {
            HoldersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- the company, the end

    /// <summary>Another company, or none: the windows of the one before close. Returned is what was typed in them and nobody saved.</summary>
    public IReadOnlyList<Place> FollowCompany() => [.. _open.Where(window => !window.IsAtHome).ToList().SelectMany(window => window.CloseWithInput())];

    /// <summary>A module is off, or a right is gone: the windows with its pages close.</summary>
    public void FollowMenu()
    {
        foreach (var window in _open.Where(window => window.IsGone).ToList())
        {
            window.CloseNow();
        }
    }

    public void CloseAll()
    {
        foreach (var window in _open.ToList())
        {
            window.CloseNow();
        }
    }

    public void Hide()
    {
        _hidden = [.. _open.Where(window => window.IsVisible)];
        _hidden.ForEach(window => window.Hide());
    }

    /// <summary>What <see cref="Hide"/> hid.</summary>
    public void ShowAgain()
    {
        var hidden = _hidden;
        _hidden = [];
        hidden.ForEach(window => window.Show());
    }

    /// <summary>Says <see cref="Changed"/>.</summary>
    public void Say() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>Tells a page that is no form who holds the records it can do something with, and that this changed.</summary>
internal sealed class HoldWatch
{
    private readonly Control _page;
    private readonly Action _changed;
    private SideWindows? _windows;

    public HoldWatch(Control page, Action changed)
    {
        (_page, _changed) = (page, changed);
        Ui.WhileShown(page, Subscribe, Unsubscribe, () => { });
    }

    /// <summary>Why nothing is done with a record another window has.</summary>
    public static string Reason => T("Das ist gerade in einem anderen Fenster offen.", "This is open in another window right now.");

    /// <summary>Why nothing is done with a draft somebody types in.</summary>
    public static string InputReason => T("Daran ist in einem anderen Fenster etwas noch nicht gespeichert.", "Something about this is not saved yet in another window.");

    /// <summary>Another window than the page's has the record open.</summary>
    public bool IsHeld(PageSubject subject) => HolderOf(subject) is not null;

    /// <summary>And something is typed there that nobody saved.</summary>
    public bool IsTypedIn(PageSubject subject) => HolderOf(subject)?.HasInputFor(subject) == true;

    private PageWindow? HolderOf(PageSubject subject) => Ui.MainOf(_page) is { } window ? window.Main.Sides.HolderOf(subject, window) : null;

    private void Subscribe()
    {
        _windows = Ui.MainOf(_page)?.Main.Sides;
        if (_windows is not null)
        {
            _windows.HoldersChanged += OnChanged;
        }
    }

    private void Unsubscribe()
    {
        if (_windows is not null)
        {
            _windows.HoldersChanged -= OnChanged;
            _windows = null;
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (_windows is not null)
        {
            _changed();
        }
    });
}

/// <summary>A page with a list whose rows are records.</summary>
internal interface IListsRecords
{
    /// <summary>The record of the row that has the keyboard; null: the keyboard is elsewhere.</summary>
    PageSubject? ChosenWithKeyboard { get; }
}
