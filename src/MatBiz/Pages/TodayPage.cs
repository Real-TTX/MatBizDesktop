using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatBiz.Contracts.Home;
using MatBiz.Contracts.Todos;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// "Heute", the first page: the greeting, the figures of a period and what needs doing, as the server puts them together (<c>GET home</c>). A server that has no such page yet, or none that
/// answers, leaves the greeting, the company and the ways to the pages. Without a connection it is the way to a server.
/// </summary>
public sealed class TodayPage : UserControl
{
    private static readonly HomePeriod[] Periods = [HomePeriod.Week, HomePeriod.Month, HomePeriod.Quarter, HomePeriod.Year];

    private readonly MatPage _page = new(T("Heute", "Today"));
    private readonly ListBox _periods;
    private readonly HomeTiles _tiles;
    private readonly FreshAnswer _answer;
    private readonly List<Button> _doneButtons = [];
    private readonly HashSet<Guid> _closing = []; // on their way to the server
    private readonly Dictionary<Guid, long> _closed = []; // closed here, by the revision they have since: an answer that was on its way still names them
    private readonly ContentControl _cards = new() { Margin = new Thickness(4, 4, 16, 8), VerticalAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Control _sheet;
    private object? _company; // whose home it is: another company never shows it
    private HomeDto? _home;
    private bool _hasAnswer;
    private HomePeriod? _wanted;
    private bool _isShowingPeriod;
    private IReadOnlyList<OfferedServer> _offered = []; // what the page without a server suggests
    private string? _said; // the sentence about the connection, while the page shows one
    private (DateTimeOffset At, HashSet<Guid> Above)? _moved; // when a point left the list last, and the points that stand where they stood
    private (Guid Todo, NavigationMethod How)? _unfocused; // the point whose "Erledigt" had the keyboard when it was switched off

    public TodayPage()
    {
        Content = _page;
        _tiles = new HomeTiles(href => Ui.MainOf(this)?.OpenHref(href));
        _periods = new ListBox
        {
            ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 }),
            ItemsSource = Periods.Select(period => new ListBoxItem { Content = NameOf(period), Tag = period, Margin = default }.Themed("MatChoiceRow")).ToList(),
        }.Themed("MatList");
        AutomationProperties.SetName(_periods, T("Zeitraum", "Period"));
        _periods.SelectionChanged += (_, _) => OnPeriodChosen();
        _page.AddHeaderButton(_periods);

        // the cards scroll below the head; the room at the edges is for the ring of a focused card and for the scroll bar
        _sheet = WithNote(new ScrollViewer { Content = _cards, Margin = new Thickness(-4, -4, -16, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Ui.WhileShown(this, Subscribe, Unsubscribe, Show);
        _answer = new FreshAnswer(this, LoadAsync);
        Show();
    }

    /// <summary>"Server verbinden" or "Neu verbinden"; null while MatBiz is connected.</summary>
    internal Button? ActionButton { get; private set; }

    /// <summary>The page is waiting for the server.</summary>
    internal bool IsLoading => _answer.IsAsking;

    internal string Title => _page.Title;

    internal string? Subtitle => _page.Subtitle;

    internal MatInfoBar Message => _page.Message;

    /// <summary>How many points stand under "Zu erledigen".</summary>
    internal int Rows => _doneButtons.Count;

    /// <summary>"Erledigt" of each point.</summary>
    internal IReadOnlyList<Button> DoneButtons => _doneButtons;

    /// <summary>What stands below the head, null while the first answer is on its way.</summary>
    internal Control? Body => _page.Body;

    internal ListBox PeriodSwitch => _periods;

    internal static string NameOf(HomePeriod period) => period switch
    {
        HomePeriod.Week => T("Woche", "Week"),
        HomePeriod.Quarter => T("Quartal", "Quarter"),
        HomePeriod.Year => T("Jahr", "Year"),
        _ => T("Monat", "Month"),
    };

    /// <summary>Says why the person is here again, until they go on or open another company.</summary>
    internal void Tell(string message)
    {
        if (!ReferenceEquals(_company, Session.Client))
        {
            Show(); // it takes away what was said about the company before
        }

        _page.Message.Show(message);
    }

    private void Subscribe()
    {
        ConnectionService.Changed += OnChanged;
        Session.Changed += OnChanged;
        SyncService.StatusChanged += OnStatusChanged;
        CloudService.StatusChanged += OnOffersChanged;
        ServerDirectory.Changed += OnOffersChanged;
    }

    private void Unsubscribe()
    {
        ConnectionService.Changed -= OnChanged;
        Session.Changed -= OnChanged;
        SyncService.StatusChanged -= OnStatusChanged;
        CloudService.StatusChanged -= OnOffersChanged;
        ServerDirectory.Changed -= OnOffersChanged;
        _unfocused = null;
        _page.Message.Hide();
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Show);

    /// <summary>MatCloud matters here only as long as there is no server.</summary>
    private void OnOffersChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (ConnectionService.Current is null && !_offered.SequenceEqual(ServerDirectory.ListOffered()))
        {
            Show();
        }
    });

    /// <summary>It comes with every sync: only the buttons change, and the page while it speaks of the connection or waits for a server that turns out to be away.</summary>
    private void OnStatusChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        ShowWhatCanBeClosed();
        if (_said is not null ? ConnectionService.Current is { } connection && SyncViews.Sentence(connection, SyncService.Status) != _said : _page.Body is null && IsAway)
        {
            Show();
        }
    });

    /// <summary>
    /// "Erledigt" is off without the server, and for a point whose call is on its way. A button that is switched off loses the keyboard: it comes back to the one of the same point, also when the
    /// list was drawn anew meanwhile, unless the person is somewhere else by then.
    /// </summary>
    private void ShowWhatCanBeClosed()
    {
        foreach (var button in _doneButtons)
        {
            var todo = (Guid)button.Tag!;
            var isOn = CanBeClosed(todo);
            if (!isOn && button.FocusWithin() is { } how)
            {
                _unfocused = (todo, how);
            }

            button.IsEnabled = isOn;
        }

        if (_unfocused is { } last && _doneButtons.Find(button => last.Todo.Equals(button.Tag)) is { IsEnabled: true } back)
        {
            _unfocused = null;
            Ui.GiveFocusBack(back, last.How);
        }
    }

    private bool CanBeClosed(Guid todo) => SyncService.CanWrite && !_closing.Contains(todo);

    private static bool IsAway => SyncService.Status.State == SyncState.Offline;

    private async Task LoadAsync(CancellationToken ct)
    {
        if (Session.Company is null)
        {
            return;
        }

        var wanted = _wanted;
        var answer = await ShellService.HomeAsync(wanted, ct);
        ct.ThrowIfCancellationRequested();
        if (answer.State == AnswerState.Outdated)
        {
            return;
        }

        var isNews = !_hasAnswer || wanted is not null;
        _hasAnswer = true;
        _wanted = null; // the server remembers the period; without an answer the switch goes back to the one of the figures
        if (answer.State != AnswerState.NotReached && !ShellService.IsSame(_home, answer.Value))
        {
            (_home, isNews) = (answer.Value, true);
        }

        if (isNews)
        {
            Show(); // else the page stays as it is, with its focus
        }
    }

    private void OnPeriodChosen()
    {
        if (!_isShowingPeriod && (_periods.SelectedItem as ListBoxItem)?.Tag is HomePeriod period)
        {
            _wanted = period;
            _answer.Ask(isOther: true);
        }
    }

    private void Show()
    {
        if (!ReferenceEquals(_company, Session.Client))
        {
            (_company, _home, _hasAnswer, _wanted) = (Session.Client, null, false, null);
            _closed.Clear();
            (_moved, _unfocused) = (null, null);
            _page.Message.Hide(); // it spoke of the company before
        }

        ActionButton = null;
        _doneButtons.Clear();
        var connection = ConnectionService.Current;
        _said = connection is null || (connection.State == ConnectionState.Connected && Session.Me is not null) ? null : SyncViews.Sentence(connection, SyncService.Status);
        var home = connection is { State: ConnectionState.Connected } && Session.Company is not null ? _home : null;
        _page.ShowTools(home is { Tiles.Count: > 0 }); // a period of what, else?
        switch (connection)
        {
            case null:
                Head(T("Heute", "Today"), null);
                _page.Body = Start(ServerDirectory.ListOffered());
                break;
            case { State: not ConnectionState.Connected }:
                Head(T("Heute", "Today"), null);
                _page.Body = new MatEmptyState("plug", ConnectionViews.Word(connection.State), _said!, Action("globe", T("Neu verbinden", "Reconnect"), window => window.ShowConnection(connection.Id)));
                break;
            case var _ when Session.Me is null:
                Head(Greeting(), null);
                _page.Body = WithNote(new MatEmptyState("briefcase", connection.CompanyName.Length > 0 ? connection.CompanyName : T("Keine Firma", "No company"), _said!));
                break;
            case var _ when Session.Company is null:
                Head(Greeting(), null);
                _page.Body = WithNote(new MatEmptyState("briefcase", T("Keine Firma", "No company"), T("Dein Konto arbeitet noch in keiner Firma.", "Your account does not work in a company yet.")));
                break;
            case var _ when home is not null:
                Head(home.Greeting, $"{home.Date} · {DueSentence(home.DueCount - (home.Todos ?? []).Count(todo => todo.IsDue && IsClosed(todo)))}");
                ShowPeriod(_wanted ?? home.Period);
                ShowCards(CardsOf(home) ?? QuickLinks());
                break;
            case var _ when !_hasAnswer && !IsAway:
                Head(Greeting(), OwnLine());
                _page.Body = null; // the answer comes in a moment: nothing that is gone again then
                break;
            default:
                Head(Greeting(), OwnLine());
                ShowCards(QuickLinks());
                break;
        }
    }

    private static string OwnLine() => $"{AppClock.Now.ToString("D", CultureInfo.CurrentCulture)} · {Session.Company!.Name}";

    /// <summary>Other cards in the same place: how far the person had scrolled stays, and the focus goes to the same button, when it is still there.</summary>
    private void ShowCards(Control cards)
    {
        var focused = _cards.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.IsFocused);
        var (method, name) = (focused?.FocusWithin(), focused is null ? null : AutomationProperties.GetName(focused));
        _cards.Content = cards;
        _page.Body = _sheet;
        if (method is { } how)
        {
            Dispatcher.UIThread.Post(() => _cards.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => AutomationProperties.GetName(button) == name)?.Focus(how), DispatcherPriority.Loaded);
        }
    }

    private bool IsClosed(TodoDto todo) => _closed.TryGetValue(todo.Id, out var revision) && todo.Revision <= revision;

    private void Head(string title, string? subtitle) => (_page.Title, _page.Subtitle) = (title, subtitle);

    private void ShowPeriod(HomePeriod period)
    {
        _isShowingPeriod = true;
        _periods.SelectedIndex = Array.IndexOf(Periods, period);
        _isShowingPeriod = false;
    }

    /// <summary>The figures, then what needs doing and the lists beside each other. Null: there is nothing of any kind.</summary>
    private StackPanel? CardsOf(HomeDto home)
    {
        var figures = new TileGrid(220, 4);
        var cards = new TileGrid(420, 2);
        var todos = (home.Todos ?? []).Where(todo => !IsClosed(todo)).ToList();
        var hasTodos = false;
        foreach (var tile in home.Tiles ?? [])
        {
            if (tile.Kind == TileKind.Todos || tile.Todos is not null)
            {
                if (todos.Count > 0 && !hasTodos)
                {
                    cards.Children.Add(TodoCard(tile, home, todos));
                    hasTodos = true;
                }
            }
            else if (_tiles.Of(tile) is { } drawn)
            {
                (HomeTiles.IsFigure(tile) ? figures : cards).Children.Add(drawn);
            }
        }

        if (todos.Count > 0 && !hasTodos)
        {
            cards.Children.Insert(0, TodoCard(null, home, todos)); // points without the tile that belongs to them
        }

        var content = new StackPanel { Spacing = MatTokens.Size.Space4 };
        content.Children.AddRange(new Control[] { figures, cards }.Where(grid => ((Panel)grid).Children.Count > 0));
        return content.Children.Count > 0 ? content : null;
    }

    /// <summary>"Zu erledigen": as many as the server sends for the first page, the rest stands behind the link.</summary>
    private Border TodoCard(TileDto? tile, HomeDto home, List<TodoDto> todos)
    {
        var rows = new StackPanel();
        rows.Children.AddRange(todos.Take(MostTodos).Select(TodoRow));
        int? open = tile?.Todos is { } all ? Math.Max(todos.Count, all.Open - (home.Todos.Count - todos.Count)) : null; // only the tile says how many there are
        return HomeTiles.Card(tile?.Title ?? T("Zu erledigen", "To do"), open, tile?.MoreText ?? T("Alle Aufgaben", "All tasks"), () => Ui.MainOf(this)?.OpenHref(tile?.Href ?? "/Todos"), rows);
    }

    /// <summary>The server sends five; a longer answer does not make the page endless.</summary>
    private const int MostTodos = 10;

    private Control TodoRow(TodoDto todo)
    {
        var tone = todo.Severity switch
        {
            TodoSeverity.Urgent => MatTone.Danger,
            TodoSeverity.Warn => MatTone.Warning,
            _ => MatTone.Info,
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        row.Children.Add(Ui.Cell(MatLayout.IconTile(NavViews.IconOf(todo.Icon, "list-checks"), 34, 17, tone), 0, 0));
        var words = HomeTiles.TwoLines(todo.Title, todo.Line is { Length: > 0 } line ? line : todo.Note, mostLines: 2);
        words.Margin = new Thickness(12, 0, 0, 0);
        row.Children.Add(Ui.Cell(words, 0, 1));
        if (todo is { ActionHref: { Length: > 0 } href, ActionTitle: { Length: > 0 } title })
        {
            var action = new Button { Content = title, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(action, $"{title}: {todo.Title}");
            action.Click += (_, _) => Ui.MainOf(this)?.OpenHref(href);
            row.Children.Add(Ui.Cell(action, 0, 2));
        }

        var done = new Button { Content = new MatIcon { Icon = "check", Size = 18 }, Tag = todo.Id, IsEnabled = CanBeClosed(todo.Id), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Icon");
        ToolTip.SetTip(done, T("Erledigt", "Done"));
        AutomationProperties.SetName(done, F("Erledigt: {0}", "Done: {0}", todo.Title));
        var attempt = new WriteAttempt(); // one for the point: a second press after a lost answer is the same call
        done.Click += async (_, _) => await CloseAsync(todo, attempt, done);
        _doneButtons.Add(done);
        row.Children.Add(Ui.Cell(done, 0, 3));
        return HomeTiles.Row(row);
    }

    private async Task CloseAsync(TodoDto todo, WriteAttempt attempt, Button button)
    {
        if (IsSecondPress(todo.Id) || !_closing.Add(todo.Id))
        {
            return;
        }

        var client = Session.Client;
        var method = button.FocusWithin();
        TodoDto? closed = null;
        ShowWhatCanBeClosed();
        try
        {
            await PageActions.RunAsync(_page, async () =>
            {
                try
                {
                    closed = await ShellService.CloseTodoAsync(todo.Id, attempt);
                }
                catch (BusinessException) when (!ReferenceEquals(client, Session.Client))
                {
                    // it speaks of a company that is not open any more
                }
            });
        }
        finally
        {
            _closing.Remove(todo.Id);
            ShowWhatCanBeClosed();
        }

        if (!ReferenceEquals(client, Session.Client))
        {
            return;
        }

        if (closed is null)
        {
            return;
        }

        _closed[todo.Id] = Math.Max(closed.Revision, todo.Revision);
        _unfocused = null;
        NoteMove(todo.Id, isByKeyboard: method is not null);
        Show();
        _answer.Ask(); // the next point moves up
        if (method is { } how)
        {
            // the button that had the focus is gone with its row: the keyboard goes on with the first point
            Dispatcher.UIThread.Post(() => Ui.GiveFocusBack(_doneButtons.FirstOrDefault(), how), DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// The second press of a double click, or one more for a point that has just left the list: another point stands in its place by then, and nobody chose that one. For the time of a double click
    /// after the list moved, the points that moved cannot be closed; those above stand where they stood.
    /// </summary>
    private bool IsSecondPress(Guid todo) => HasJustMoved() && !_moved!.Value.Above.Contains(todo);

    private bool HasJustMoved() =>
        _moved is { } moved && (AppClock.UtcNow - moved.At).Duration() < (TopLevel.GetTopLevel(this)?.PlatformSettings?.GetDoubleTapTime(PointerType.Mouse) ?? TimeSpan.FromMilliseconds(500));

    /// <summary>A point leaves the list: what stood below it moves up. The keyboard moves too, to the first point, so none is left where it was.</summary>
    private void NoteMove(Guid closed, bool isByKeyboard)
    {
        var shown = _doneButtons.ConvertAll(button => (Guid)button.Tag!);
        HashSet<Guid> above = isByKeyboard ? [] : [.. shown.Take(Math.Max(0, shown.IndexOf(closed)))];
        if (HasJustMoved())
        {
            above.IntersectWith(_moved!.Value.Above);
        }

        _moved = (AppClock.UtcNow, above);
    }

    /// <summary>The ways to the pages while the server has nothing to say: the ones of this program, and while it has none those in the browser.</summary>
    private Control QuickLinks()
    {
        var entries = Ui.MainOf(this)?.Model.Groups.SelectMany(group => group.Items).ToList() ?? [];
        var links = new TileGrid(200, 4) { IsFilled = false };
        foreach (var entry in entries.Any(entry => !entry.OpensInBrowser) ? entries.Where(entry => !entry.OpensInBrowser) : entries)
        {
            var words = Ui.Text(entry.Label, weight: FontWeight.SemiBold);
            (words.TextTrimming, words.Margin) = (TextTrimming.CharacterEllipsis, new Thickness(12, 0, 8, 0));
            var content = new DockPanel { Children = { Ui.Docked(MatLayout.IconTile(NavViews.IconOf(entry.Icon, "apps"), 32, 17, MatTone.Accent), Dock.Left) } };
            var link = new Button { Tag = entry.Key, Content = content, Padding = new Thickness(12, 10), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            if (entry.OpensInBrowser)
            {
                content.Children.Add(Ui.Docked(NavViews.ExternalSign(), Dock.Right));
                ToolTip.SetTip(link, NavViews.InBrowser);
                AutomationProperties.SetHelpText(link, NavViews.InBrowser);
            }

            content.Children.Add(words);
            AutomationProperties.SetName(link, entry.Label);
            link.Use(Button.CornerRadiusProperty, "Mat.RadiusLg").Use(Button.BorderBrushProperty, "Mat.Border");
            link.Click += (_, _) => Ui.MainOf(this)?.Show(entry.Key);
            links.Children.Add(link);
        }

        return links;
    }

    /// <summary>The menu is another one: the ways to the pages follow it.</summary>
    internal void OnMenuChanged()
    {
        if (_home is not { Tiles.Count: > 0 } && Session.Company is not null)
        {
            Show();
        }
    }

    private static string DueSentence(int due) => due switch
    {
        <= 0 => T("Heute ist nichts fällig", "Nothing is due today"),
        1 => T("1 Ding braucht dich heute", "1 thing needs you today"),
        _ => F("{0} Dinge brauchen dich heute", "{0} things need you today", due),
    };

    /// <summary>The greeting of the server, for one that has none.</summary>
    private static string Greeting()
    {
        var hello = AppClock.Now.Hour switch
        {
            < 11 => T("Guten Morgen", "Good morning"),
            < 18 => T("Guten Tag", "Good afternoon"),
            _ => T("Guten Abend", "Good evening"),
        };
        return Session.Me?.Person?.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } name ? $"{hello}, {name}" : hello;
    }

    private static DockPanel WithNote(Control body) => new() { Children = { Ui.Docked(new OfflineNote(), Dock.Top), body } };

    /// <summary>The page without a server: the one MatCloud knows is a click away; several stand on the page of the connections.</summary>
    private MatEmptyState Start(IReadOnlyList<OfferedServer> offered)
    {
        _offered = offered;
        return offered switch
        {
            [var server] => new MatEmptyState("server", server.Title, F("Diesen Server kennt deine MatCloud: {0}", "Your MatCloud knows this server: {0}", server.Host),
                Action("globe", T("Anmelden im Browser", "Sign in in the browser"), window => window.SignInAt(server.ServerUrl))),
            [_, ..] => new MatEmptyState("server", T("Noch kein Server verbunden", "No server connected yet"),
                F("Deine MatCloud kennt {0} Server.", "Your MatCloud knows {0} servers.", offered.Count),
                Action("plug", T("Server verbinden", "Connect a server"), window => window.ShowConnections())),
            _ => new MatEmptyState("server", T("Noch kein Server verbunden", "No server connected yet"),
                T("Gib die Adresse deines MatBiz-Servers ein und melde dich im Browser an.", "Enter the address of your MatBiz server and sign in in the browser."),
                Action("plug", T("Server verbinden", "Connect a server"), window => window.ShowConnection(null))),
        };
    }

    private Button Action(string icon, string text, Action<MainWindow> action)
    {
        ActionButton = new Button { Content = new MatIconLabel(icon, text) }.Themed("MatButton.Primary");
        ActionButton.Click += (_, _) =>
        {
            if (Ui.MainOf(this) is { } window)
            {
                action(window.Main);
            }
        };
        return ActionButton;
    }
}
