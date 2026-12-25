using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Pages;

/// <summary>
/// A connection to a MatBiz server: the address and "Anmelden im Browser". The server's page opens, MatBiz shows the code to compare, and when the person allowed this computer there, the
/// connection is made; nobody types a password here or copies a key. A connection that is there can be checked, signed in again (also at another address or with another account) and
/// disconnected. Leaving the page cancels a sign-in.
/// </summary>
public sealed class ConnectionForm : UserControl
{
    private readonly MatPage _page = new("");
    private readonly MatFormFields _fields = new();
    private readonly MatFacts _facts = new();
    private readonly Border _card;
    private readonly TextBlock _cardText = new() { TextWrapping = TextWrapping.Wrap };
    private Guid? _id;
    private MatDeviceStart? _start;
    private CancellationTokenSource? _signingIn;

    /// <summary>The form of a connection, or an empty one (null).</summary>
    public ConnectionForm(Guid? id)
    {
        _id = id;
        SignInButton.Click += async (_, _) => await SignInAsync();
        CheckButton.Click += async (_, _) => await CheckAsync();
        BackButton.Click += (_, _) => Ui.MainOf(this)?.ShowConnections();
        DisconnectButton.Click += async (_, _) => await DisconnectAsync();
        OpenPageButton.Click += (_, _) =>
        {
            if (_start is { } start)
            {
                Ui.OpenExternal(start.VerificationUrl);
            }
        };
        CancelButton.Click += (_, _) => _signingIn?.Cancel();
        DisconnectButton.Themed("MatButton.Danger");
        AutomationProperties.SetLiveSetting(CodeText, AutomationLiveSetting.Polite);

        _card = new Border
        {
            IsVisible = false,
            Padding = new Thickness(24, 20),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = T("Dein Code", "Your code") }.Themed("MatText.SectionTitle"),
                    CodeText,
                    _cardText,
                    new MatActionBar { Margin = new Thickness(0, 6, 0, 0), Children = { OpenPageButton, CancelButton } },
                },
            },
        }.Themed("MatCard");
        CodeText.Use(TextBlock.ForegroundProperty, "Mat.AccentText");

        _page.Body = MatPage.FormBody(new StackPanel
        {
            Spacing = 20,
            Children = { _fields.Add(ConnectionService.AddressField, T("Adresse", "Address"), AddressBox), _facts, _card },
        });
        _page.SetFooter(MatPage.FormActions(SignInButton, BackButton, DisconnectButton, CheckButton));
        Content = _page;

        Load(withAddress: true);
        Ui.WhileShown(this, () => ConnectionService.Changed += OnChanged, () =>
        {
            ConnectionService.Changed -= OnChanged;
            _signingIn?.Cancel(); // the page is left: nobody waits for the browser any more
        }, () => Load(withAddress: false));
    }

    internal TextBox AddressBox { get; } = new() { Watermark = "https://matbiz.example.com" };

    internal Button SignInButton { get; } = new() { Content = new MatIconLabel(), IsDefault = true };

    internal Button CheckButton { get; } = new() { Content = new MatIconLabel("refresh", T("Prüfen", "Check")) };

    internal Button BackButton { get; } = new() { Content = new MatIconLabel("back", T("Zurück", "Back")) };

    internal Button DisconnectButton { get; } = new() { Content = new MatIconLabel("logout", T("Trennen", "Disconnect")) };

    internal Button OpenPageButton { get; } = new() { Content = new MatIconLabel("external", T("Seite noch einmal öffnen", "Open the page again")) };

    internal Button CancelButton { get; } = new() { Content = new MatIconLabel("x", T("Abbrechen", "Cancel")) };

    /// <summary>The code of a sign-in, as the browser shows it too.</summary>
    internal SelectableTextBlock CodeText { get; } = new() { FontSize = 36, FontWeight = FontWeight.SemiBold, LetterSpacing = 2 };

    internal bool IsSigningIn => _card.IsVisible;

    /// <summary>Somebody types an address or is in the browser for the sign-in: MatBiz must not end by itself now. Leaving the page asks nothing, both are quickly done again.</summary>
    internal bool IsInUse => IsSigningIn || (AddressBox.Text ?? "").Trim() != ((_id is { } id ? ConnectionService.Find(id)?.ServerUrl : null) ?? "");

    internal MatInfoBar Message => _page.Message;

    internal string? AddressError => _fields.Find(ConnectionService.AddressField)?.Error;

    /// <summary>"Anmelden im Browser" and "Neu verbinden".</summary>
    internal async Task SignInAsync()
    {
        if (_signingIn is not null)
        {
            return;
        }

        using var signingIn = _signingIn = new CancellationTokenSource();
        Connection? connection = null;
        ShowSignIn(true);
        try
        {
            var progress = new Progress<MatDeviceStart>(ShowCode);
            await PageActions.RunAsync(_page, async () => connection = _id is { } id
                ? await ConnectionService.ReconnectAsync(id, AddressBox.Text ?? "", Ui.OpenExternal, progress, signingIn.Token)
                : await ConnectionService.ConnectAsync(AddressBox.Text ?? "", Ui.OpenExternal, progress, signingIn.Token), fields: _fields);
        }
        finally
        {
            _signingIn = null;
            ShowSignIn(false);
        }

        if (connection is not null)
        {
            _id = connection.Id;
            Load(withAddress: true);
            _page.Message.Show(ConnectionViews.Sentence(connection), MatInfoSeverity.Success);
        }
    }

    /// <summary>The snapshots: the card as it stands while the person is in the browser.</summary>
    internal void ShowSample(string address, MatDeviceStart start)
    {
        AddressBox.Text = address;
        ShowSignIn(true);
        ShowCode(start);
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(() => Load(withAddress: false));

    /// <summary>Shows the connection as it is stored; the address only when nobody may be typing one.</summary>
    private void Load(bool withAddress)
    {
        var connection = _id is { } id ? ConnectionService.Find(id) : null;
        if (connection is null && _id is not null)
        {
            _id = null; // disconnected: the form connects a server again
        }

        _page.Title = connection?.Host ?? T("Server verbinden", "Connect a server");
        if (withAddress)
        {
            AddressBox.Text = connection?.ServerUrl ?? "";
        }

        _facts.IsVisible = connection is not null;
        _facts.Facts = connection is null
            ? []
            :
            [
                new MatFact(T("E-Mail", "E-mail"), connection.AccountName),
                new MatFact(T("Firma", "Company"), connection.CompanyName.Length > 0 ? connection.CompanyName : "–"),
                new MatFact(T("Zustand", "State"), ConnectionViews.Word(connection.State)),
                new MatFact(T("Geprüft", "Checked"), Formats.When(connection.CheckedAt)),
            ];

        var label = (MatIconLabel)SignInButton.Content!;
        (label.Icon, label.Text) = connection is null ? ("globe", T("Anmelden im Browser", "Sign in in the browser")) : ("globe", T("Neu verbinden", "Reconnect"));
        if (connection is not { State: ConnectionState.Connected })
        {
            SignInButton.Themed("MatButton.Primary");
        }
        else
        {
            SignInButton.ClearValue(ThemeProperty);
        }

        CheckButton.IsVisible = DisconnectButton.IsVisible = connection is not null;
        if (connection is not null && connection.State != ConnectionState.Connected)
        {
            _page.Message.Show(ConnectionViews.Sentence(connection), MatInfoSeverity.Warning);
        }
    }

    private void ShowSignIn(bool isSigningIn)
    {
        _start = null;
        CodeText.Text = "–";
        _cardText.Text = T("MatBiz fragt den Server nach einem Code.", "MatBiz asks the server for a code.");
        OpenPageButton.IsEnabled = false;
        _card.IsVisible = isSigningIn;
        _facts.IsVisible = !isSigningIn && _id is not null;
        AddressBox.IsReadOnly = isSigningIn;
        _page.ShowTools(!isSigningIn);
    }

    private void ShowCode(MatDeviceStart start)
    {
        if (!_card.IsVisible)
        {
            return; // cancelled meanwhile
        }

        _start = start;
        CodeText.Text = start.UserCode;
        _cardText.Text = T("Erlaube diesen Computer im Browser, wenn dort derselbe Code steht.", "Allow this computer in the browser if it shows the same code.");
        OpenPageButton.IsEnabled = true;
    }

    private async Task CheckAsync()
    {
        if (_id is not { } id)
        {
            return;
        }

        Connection? connection = null;
        AddressBox.Text = ConnectionService.Find(id)?.ServerUrl ?? AddressBox.Text; // the connection is checked, not what stands in the field
        await PageActions.RunAsync(_page, async () => connection = await ConnectionService.CheckAsync(id), fields: _fields, button: CheckButton);
        Load(withAddress: false);
        if (connection is { State: ConnectionState.Connected })
        {
            _page.Message.Show(ConnectionViews.Sentence(connection), MatInfoSeverity.Success);
        }
    }

    private async Task DisconnectAsync()
    {
        if (_id is { } id && ConnectionService.Find(id) is { } connection
            && await PageActions.RunAsync(_page, () => ConnectionViews.DisconnectAsync(Ui.WindowOf(this), connection), button: DisconnectButton)
            && ConnectionService.Find(id) is null)
        {
            Ui.MainOf(this)?.ShowConnections();
        }
    }
}
