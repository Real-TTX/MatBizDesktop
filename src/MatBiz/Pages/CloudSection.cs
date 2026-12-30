using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Pages;

/// <summary>
/// The section "MatCloud" below the connections: whether this computer is signed in there, and under "Server aus MatCloud" the servers of the person's other computers. "Anmelden im Browser"
/// signs in at one of them like at any other server; nothing connects by itself.
/// </summary>
public sealed class CloudSection : UserControl
{
    /// <summary>Room for three servers, and in a small window for one and the beginning of the next, so it shows that there are more.</summary>
    private const double MostHeight = 150, LeastHeight = 62;

    /// <summary>What stands above and the rest of this section need: the table of the connections, or the words and the button of a page without any.</summary>
    private const double RestWithTable = 280, RestWithoutConnection = 366;

    private readonly TextBlock _sentence = Ui.Text("", "MatText.Muted");
    private readonly MatIconLabel _action = new();
    private readonly StackPanel _offers = new();
    private readonly StackPanel _offered;
    private readonly ScrollViewer _scroll;

    public CloudSection()
    {
        _sentence.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(_sentence, AutomationLiveSetting.Polite);
        ActionButton = new Button { Content = _action, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        ActionButton.Click += (_, _) => Ui.MainOf(this)?.Main.ShowCloud();
        AutomationProperties.SetHelpText(ActionButton, "MatCloud"); // the page has another "Bearbeiten"
        var head = Row("cloud", new StackPanel { Children = { Ui.Text("MatCloud", weight: FontWeight.SemiBold), _sentence } }, ActionButton);

        // the room at the right is for the scroll bar
        _scroll = new ScrollViewer { MaxHeight = MostHeight, Margin = new Thickness(0, 0, -12, 0), Padding = new Thickness(0, 0, 12, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _offers };
        _offered = new StackPanel { Children = { Ui.Line(new Thickness(0, 12)), Ui.Text(T("Server aus MatCloud", "Servers from MatCloud"), "MatText.FieldLabel"), _scroll } };
        Content = Ui.Card(new StackPanel { Children = { head, _offered } }, new Thickness(16, 12));

        Ui.WhileShown(this, () =>
        {
            CloudService.StatusChanged += OnChanged;
            ServerDirectory.Changed += OnChanged;
            ConnectionService.Changed += OnChanged;
        }, () =>
        {
            CloudService.StatusChanged -= OnChanged;
            ServerDirectory.Changed -= OnChanged;
            ConnectionService.Changed -= OnChanged;
        }, Load);
        Load();
    }

    /// <summary>"Mit MatCloud verbinden", later the way to the page of the sign-in.</summary>
    internal Button ActionButton { get; }

    internal string Sentence => _sentence.Text ?? "";

    /// <summary>"Anmelden im Browser" of every offered server.</summary>
    internal IReadOnlyList<Button> SignInButtons { get; private set; } = [];

    /// <summary>The connections come first: the page says how high the room for both is.</summary>
    internal void FitInto(double height, bool hasConnections) =>
        _scroll.MaxHeight = Math.Clamp(height - (hasConnections ? RestWithTable : RestWithoutConnection), LeastHeight, MostHeight);

    private static DockPanel Row(string icon, Control words, Button action)
    {
        words.Margin = new Thickness(12, 0, 0, 0);
        words.VerticalAlignment = VerticalAlignment.Center;
        return new DockPanel { Children = { Ui.Docked(MatLayout.IconTile(icon, 32, 17, MatTone.Accent), Dock.Left), Ui.Docked(action, Dock.Right), words } };
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Load);

    private void Load()
    {
        var account = CloudService.Account;
        _sentence.Text = CloudViews.Sentence(account);
        (_action.Icon, _action.Text) = account?.State switch
        {
            null => ("link", T("Mit MatCloud verbinden", "Connect to MatCloud")),
            CloudState.Lost => ("globe", T("Neu verbinden", "Reconnect")),
            _ => ("edit", T("Bearbeiten", "Edit")),
        };

        var offered = ServerDirectory.ListOffered();
        _offered.IsVisible = offered.Count > 0;
        if (!offered.SequenceEqual(SignInButtons.Select(button => (OfferedServer)button.Tag!)))
        {
            Show(offered); // else the rows stay as they are, with the focus
        }
    }

    private void Show(IReadOnlyList<OfferedServer> offered)
    {
        _offers.Children.Clear();
        var buttons = new List<Button>();
        foreach (var server in offered)
        {
            var name = Ui.Text(server.Title, weight: FontWeight.SemiBold);
            var host = Ui.Text(server.Host, "MatText.Muted");
            name.TextTrimming = host.TextTrimming = TextTrimming.CharacterEllipsis;
            name.TextWrapping = host.TextWrapping = TextWrapping.NoWrap;
            var button = new Button { Tag = server, Content = new MatIconLabel("globe", T("Anmelden im Browser", "Sign in in the browser")), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            AutomationProperties.SetHelpText(button, server.Host);
            button.Click += (_, _) => Ui.MainOf(this)?.Main.SignInAt(server.ServerUrl);
            buttons.Add(button);
            var row = Row("server", new StackPanel { Children = { name, host } }, button);
            row.Margin = new Thickness(0, 8, 0, 0);
            _offers.Children.Add(row);
        }

        SignInButtons = buttons;
    }
}
