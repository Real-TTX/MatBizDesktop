using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Pages;

namespace MatBiz;

/// <summary>
/// A document, a contact, an item or a list in a window of its own beside the main window: the same page without the menu. What the page opens opens here, what belongs to the whole program (the
/// connections, the settings, the drafts that wait) in the main window. Its place is remembered for each kind. <see cref="SideWindows"/> makes it and closes it with its company.
/// </summary>
public partial class SideWindow : PageWindow
{
    private readonly (Guid? Connection, Guid? Company) _home = Here;
    private TextBlock? _titleOf; // the title of the page that is open
    private bool _mayClose;

    /// <summary>For the previewer and the loader of XAML.</summary>
    public SideWindow()
        : this(null!, null!)
    {
    }

    internal SideWindow(MainWindow main, Place first)
    {
        Main = main;
        InitializeComponent();
        (RootKey, Kind) = (first.Page is IShowsRecord ? null : first.Key, KindOf(first));
        TitleBar.Logo = Ui.Logo;
        Company.Text = Session.Company?.Name;
        var size = Kind == ListKind ? new Size(1100, 760) : Kind == DocumentKind ? new Size(1080, 800) : new Size(960, 760);
        RestorePlacement(SettingsService.Get().WindowPlaces?.GetValueOrDefault(Kind) is { } saved ? new MatWindowPlacement(saved.X, saved.Y, saved.Width, saved.Height, MatWindowPlacement.ParseMode(saved.Mode))
            : new MatWindowPlacement(null, null, size.Width, size.Height), size);
        PlacementChanged += (_, place) => SettingsService.Remember(current => current with
        {
            WindowPlaces = new Dictionary<string, WindowPlace>(current.WindowPlaces ?? new Dictionary<string, WindowPlace>()) { [Kind] = new(place.X, place.Y, place.Width, place.Height, place.Mode.ToString()) },
        });
        Begin(PageHost, first);
        PrintFailures.Follow();
        Closed += (_, _) =>
        {
            PrintFailures.Unfollow();
            Watch(null);
            PageHost.Content = null; // the page follows nothing any more
        };
    }

    internal const string DocumentKind = "document";
    internal const string ListKind = "list";

    internal override MainWindow Main { get; }

    /// <summary>The entry of the menu whose list the window was opened for; null: it was opened for a record.</summary>
    internal string? RootKey { get; }

    /// <summary>What the place of the window is remembered for.</summary>
    internal string Kind { get; }

    public override NavModel Model => Main.Model;

    /// <summary>The window belongs to the company that is open now.</summary>
    internal bool IsAtHome => Here == _home;

    private protected override (Grid Root, Control[] Parts) Frame => (Root, [Body]);

    private protected override bool GoesBackByEsc => CanGoBack;

    private static (Guid? Connection, Guid? Company) Here => (Session.ConnectionId, Session.Company?.Id);

    /// <summary>Another page of the menu belongs to the main window; the list this one was opened for stays here.</summary>
    public override void Show(string key)
    {
        if (key == RootKey && Model.Find(key) is { OpensInBrowser: false } entry && PageRegistry.Find(key) is { } registered)
        {
            Go(new Place(key, registered.Page(), entry));
            return;
        }

        Main.BringForward();
        Main.Show(key);
    }

    public override void ShowOutbox(Guid? entry = null)
    {
        Main.BringForward();
        Main.ShowOutbox(entry);
    }

    public override void ShowConnection(Guid? id)
    {
        Main.BringForward();
        Main.ShowConnection(id);
    }

    /// <summary>Closes without a question and hands on what nobody saved.</summary>
    internal IReadOnlyList<Place> CloseWithInput()
    {
        var kept = TakeInputOut();
        CloseNow();
        return kept;
    }

    internal void CloseNow()
    {
        _mayClose = true;
        Close();
    }

    /// <summary>The entry of its page is gone from the menu, and nobody typed anything in it.</summary>
    internal bool IsGone => !HasOwnInput && !IsThere(Current);

    /// <summary>Nothing is left to go back to: the window has done its work.</summary>
    private protected override void ShowLast() => CloseNow();

    private protected override void OnPlaceShown() => Watch(TitleOf(Current.Page));

    private protected override bool Run(ShellCommand command)
    {
        switch (command)
        {
            case ShellCommand.CloseWindow:
                Close();
                return true;
            case ShellCommand.Today:
                Main.BringForward();
                Main.ShowToday();
                return true;
            case ShellCommand.Search:
                Main.BringForward();
                Main.ShowSearch();
                return true;
            case ShellCommand.Settings:
                Main.BringForward();
                Main.ShowSettings();
                return true;
            default:
                return base.Run(command);
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        // The system logs off, or MatBiz ends and asked already.
        var programEnds = Main.IsExiting || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;
        if (!_mayClose && !programEnds && HasOwnInput)
        {
            e.Cancel = true;
            AskAndClose();
        }

        base.OnClosing(e);
    }

    private async void AskAndClose()
    {
        if (await LetOwnInputGoAsync())
        {
            CloseNow(); // nothing happens when it closed with its last form
        }
    }

    private static string KindOf(Place place) => place.Page is not IShowsRecord { Subject: { } subject } ? ListKind : DocumentKinds.Find(subject.Type) is not null ? DocumentKind : subject.Type;

    private static TextBlock? TitleOf(Control page) => page switch
    {
        FormPage form => form.Page.TitleText,
        DocumentListPage list => list.Page.TitleText,
        ContentControl { Content: MatPage frame } => frame.TitleText,
        _ => null,
    };

    /// <summary>The window is called like its page, also when that is saved and gets its number.</summary>
    private void Watch(TextBlock? title)
    {
        if (_titleOf is not null)
        {
            _titleOf.PropertyChanged -= OnTitleChanged;
        }

        _titleOf = title;
        if (title is not null)
        {
            title.PropertyChanged += OnTitleChanged;
            ShowTitle();
        }
    }

    private void OnTitleChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBlock.TextProperty)
        {
            ShowTitle();
        }
    }

    private void ShowTitle()
    {
        Title = $"{_titleOf?.Text} – {AppInfo.DisplayName}";
        Main.Sides.Say();
    }
}
