using Avalonia.Controls;
using MatDesktop;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Pages;

/// <summary>"Verbindungen": the MatBiz servers this computer is signed in at. One of them is open; a double click shows a connection with everything that can be done with it. Below them stands <see cref="CloudSection"/>.</summary>
public sealed class ConnectionsPage : UserControl
{
    private readonly MatPage _page = new(T("Verbindungen", "Connections"));
    private readonly MatEmptyState _empty;
    private readonly DockPanel _body;
    private bool _hasAsked;

    public ConnectionsPage()
    {
        List = new MatEntryList<Connection>(T("Server suchen", "Search servers"), T("Verbindungen", "Connections"), ConnectionService.List,
            (connection, search) => MatTable.Has(connection.ServerName, search) || MatTable.Has(connection.Host, search) || MatTable.Has(connection.AccountName, search) || MatTable.Has(connection.CompanyName, search),
            connection => connection.Id);
        List.Table
            .AddColumn("Server", "3*", connection => MatTable.TwoLineCell(connection.ServerName, connection.Host))
            .AddColumn(T("E-Mail", "E-mail"), "3*", connection => MatTable.TextCell(connection.AccountName))
            .AddColumn(T("Zustand", "State"), "160", connection => ConnectionViews.Pill(connection.State))
            .AddColumn(T("Geprüft", "Checked"), "120", connection => MatTable.TextCell(Formats.When(connection.CheckedAt), "Mat.TextMuted"))
            .AddColumn(T("Offen", "Open"), "64", OpenMark);
        List.Table.EmptyText = T("Kein Server passt zur Suche.", "No server matches the search.");

        ConnectButton = NewButton("plus", T("Server verbinden", "Connect a server"), "MatButton.Primary", () => Ui.MainOf(this)?.ShowConnection(null));
        OpenButton = NewButton("plug", T("Öffnen", "Open"), null, OpenAsync);
        EditButton = NewButton("edit", T("Bearbeiten", "Edit"), null, () => Show(List.Table.SelectedItem));
        DisconnectButton = NewButton("logout", T("Trennen", "Disconnect"), "MatButton.Danger", DisconnectAsync);
        MatActionBar.SetSeparated(DisconnectButton, true);

        EmptyButton = NewButton("plus", T("Server verbinden", "Connect a server"), "MatButton.Primary", () => Ui.MainOf(this)?.ShowConnection(null));
        _empty = new MatEmptyState("server", T("Noch kein Server verbunden", "No server connected yet"),
            T("Gib die Adresse deines MatBiz-Servers ein und melde dich im Browser an.", "Enter the address of your MatBiz server and sign in in the browser."), EmptyButton)
        {
            Margin = new Avalonia.Thickness(24, 12), // less than usual: the section of MatCloud stands below it
        };

        _page.SetToolbar(List.Toolbar);
        Cloud.Margin = new Avalonia.Thickness(0, 16, 0, 0);
        _body = new DockPanel { Children = { Ui.Docked(Cloud, Dock.Bottom), new Panel { Children = { List.Table, _empty } } } };
        _body.SizeChanged += (_, _) => FitCloud();
        _page.Body = _body;
        _page.SetFooter(new MatActionBar { Children = { ConnectButton, OpenButton, EditButton, DisconnectButton } }, List.Pager);
        Content = _page;

        List.Table.SelectionChanged += (_, _) => RefreshActions();
        List.Table.ItemActivated += (_, connection) => Show(connection);
        Ui.WhileShown(this, () => ConnectionService.Changed += OnChanged, () => ConnectionService.Changed -= OnChanged, Load);
    }

    internal MatEntryList<Connection> List { get; }

    /// <summary>MatCloud and the servers it knows.</summary>
    internal CloudSection Cloud { get; } = new();

    internal Button ConnectButton { get; }

    internal Button EmptyButton { get; }

    internal Button OpenButton { get; }

    internal Button EditButton { get; }

    internal Button DisconnectButton { get; }

    internal MatInfoBar Message => _page.Message;

    private static Control OpenMark(Connection connection)
    {
        var icon = new MatIcon { Icon = "check", Size = 16, IsVisible = connection.IsOpen, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left }.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        Avalonia.Automation.AutomationProperties.SetName(icon, T("Offen", "Open"));
        return icon;
    }

    private static Button NewButton(string icon, string text, string? theme, Action click)
    {
        var button = new Button { Content = new MatIconLabel(icon, text) };
        if (theme is not null)
        {
            button.Themed(theme);
        }

        button.Click += (_, _) => click();
        return button;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Load);

    private void Load()
    {
        List.Refresh();
        var isEmpty = List.Matching.Count == 0 && ConnectionService.List().Count == 0;
        _page.ShowTools(!isEmpty);
        _empty.IsVisible = isEmpty;
        List.Table.IsVisible = !isEmpty;
        FitCloud();
        RefreshActions();
    }

    private void FitCloud() => Cloud.FitInto(_body.Bounds.Height, hasConnections: !_empty.IsVisible);

    private void RefreshActions()
    {
        var chosen = List.Table.SelectedItem;
        OpenButton.IsVisible = ConnectionService.List().Count > 1;
        OpenButton.IsEnabled = chosen is { IsOpen: false };
        EditButton.IsEnabled = DisconnectButton.IsEnabled = chosen is not null;
    }

    private void Show(Connection? connection)
    {
        if (connection is not null)
        {
            Ui.MainOf(this)?.ShowConnection(connection.Id);
        }
    }

    private async void OpenAsync()
    {
        if (List.Table.SelectedItem is { } connection)
        {
            await PageActions.RunAsync(_page, () => ConnectionService.OpenAsync(connection.Id));
        }
    }

    private async void DisconnectAsync()
    {
        if (List.Table.SelectedItem is not { } connection || _hasAsked)
        {
            return;
        }

        _hasAsked = true;
        try
        {
            await PageActions.RunAsync(_page, () => ConnectionViews.DisconnectAsync(Ui.WindowOf(this), connection));
        }
        finally
        {
            _hasAsked = false;
        }
    }
}
