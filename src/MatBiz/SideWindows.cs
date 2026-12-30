using Avalonia;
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

    /// <summary>Another window may change a record now.</summary>
    public event EventHandler? HoldersChanged;

    /// <summary>A window came, went or is called otherwise.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<SideWindow> Open => _open;

    private IEnumerable<PageWindow> All => _open.Prepend<PageWindow>(main);

    /// <summary>"In neuem Fenster öffnen" for a record: its window, or the one where it is open already. A record this client has no page for opens in the browser, as everywhere.</summary>
    public void OpenRecord(string type, Guid id)
    {
        var subject = new PageSubject(type, id);
        if (All.FirstOrDefault(window => window.Holds(subject)) is { } known)
        {
            known.ShowHeld(subject);
        }
        else if (PageRegistry.FindRecord(type) is { } record && main.Model.Find(record.Key) is { } entry)
        {
            Show(new Place(record.Key, record.Page(id), entry));
        }
        else
        {
            main.OpenRecord(type, id);
        }
    }

    /// <summary>The same for the page of an entry of the menu.</summary>
    public void OpenList(string key)
    {
        if (_open.Find(window => window.RootKey == key) is { } known)
        {
            known.BringForward();
        }
        else if (HasWindow(key) && main.Model.Find(key) is { } entry)
        {
            Show(new Place(key, PageRegistry.Find(key)!.Page(), entry));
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
            OpenRecord(chosen.Type, chosen.Id);
        }
        else if (window.CurrentPage is IShowsRecord)
        {
            if (window.TakeRecordOut() is { } place)
            {
                Show(place);
            }
        }
        else if (window is MainWindow)
        {
            OpenList(window.CurrentKey);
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

    private void Show(Place place)
    {
        var window = new SideWindow(main, place);
        while (window.WindowState == Avalonia.Controls.WindowState.Normal && _open.Exists(other => other.Position == window.Position) && CanStep(window))
        {
            window.Position += new PixelVector(Step, Step);
        }

        _open.Add(window);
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
        FollowHolders();
        main.ApplyDock();
        Say();
    }

    private static bool CanStep(SideWindow window) => window.ScreenAreas().Any(screen =>
        window.Position.X >= screen.X && window.Position.Y >= screen.Y && window.Position.X + Step + (window.Width * screen.Scaling) <= screen.Right && window.Position.Y + Step + (window.Height * screen.Scaling) <= screen.Bottom);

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

/// <summary>A page with a list whose rows are records.</summary>
internal interface IListsRecords
{
    /// <summary>The record of the row that has the keyboard; null: the keyboard is elsewhere.</summary>
    PageSubject? ChosenWithKeyboard { get; }
}
