using Avalonia.Controls;
using Avalonia.Threading;
using MatDesktop;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;

namespace MatBiz.Pages;

/// <summary>
/// A connection to a MatBiz server: the address and "Anmelden im Browser". The server's page opens, MatBiz shows the code to compare, and when the person allowed this computer there, the
/// connection is made; nobody types a password here or copies a key. A connection that is there can be checked, signed in again (also at another address or with another account) and
/// disconnected. Leaving the page cancels a sign-in.
/// </summary>
public sealed class ConnectionForm : UserControl, ISignInPage
{
    private readonly MatPage _page = new("");
    private readonly MatFormFields _fields = new();
    private readonly MatFacts _facts = new();
    private readonly InfoBar _left = new();
    private readonly DockPanel _leftRow;
    private readonly SignInCard _card;
    private readonly string _address;
    private Guid? _id;
    private CancellationTokenSource? _signingIn;

    /// <summary>The form of a connection, or an empty one (null), which may begin with the address of a server MatCloud knows.</summary>
    public ConnectionForm(Guid? id, string address = "")
    {
        (_id, _address) = (id, address);
        SignInButton.Click += async (_, _) => await SignInAsync();
        CheckButton.Click += async (_, _) => await CheckAsync();
        BackButton.Click += (_, _) => Ui.MainOf(this)?.Main.ShowConnections();
        DisconnectButton.Click += async (_, _) => await DisconnectAsync();
        DisconnectButton.Themed("MatButton.Danger");
        _card = new SignInCard(() => _signingIn?.Cancel());
        DiscardLeftButton.Margin = new Avalonia.Thickness(MatTokens.Size.Space3, 0, 0, 0);
        DiscardLeftButton.Click += async (_, _) => await DiscardLeftAsync();
        _left.Margin = default;
        _leftRow = new DockPanel { IsVisible = false, Children = { Ui.Docked(DiscardLeftButton, Dock.Right), _left } };
        _page.Body = MatPage.FormBody(new StackPanel
        {
            Spacing = 20,
            Children = { _fields.Add(ConnectionService.AddressField, T("Adresse", "Address"), AddressBox), _facts, _leftRow, _card },
        });
        _page.SetFooter(MatPage.FormActions(SignInButton, BackButton, DisconnectButton, CheckButton));
        Content = _page;

        Load(withAddress: true);
        Ui.WhileShown(this, () =>
        {
            ConnectionService.Changed += OnChanged;
            Outbox.Changed += OnChanged;
            Session.Changed += OnChanged;
        }, () =>
        {
            ConnectionService.Changed -= OnChanged;
            Outbox.Changed -= OnChanged;
            Session.Changed -= OnChanged;
            _signingIn?.Cancel(); // the page is left: nobody waits for the browser any more
        }, () => Load(withAddress: false));
    }

    internal TextBox AddressBox { get; } = new() { Watermark = "https://matbiz.example.com" };

    internal Button SignInButton { get; } = new() { Content = new MatIconLabel(), IsDefault = true };

    internal Button CheckButton { get; } = new() { Content = new MatIconLabel("refresh", T("Prüfen", "Check")) };

    internal Button BackButton { get; } = new() { Content = new MatIconLabel("back", T("Zurück", "Back")) };

    internal Button DisconnectButton { get; } = new() { Content = new MatIconLabel("logout", T("Trennen", "Disconnect")) };

    /// <summary>"Verwerfen" for the drafts of a company the person is not in any more.</summary>
    internal Button DiscardLeftButton { get; } = Ui.Button("trash", T("Verwerfen", "Discard"), "MatButton.Danger");

    /// <summary>What it says about them; null: there are none.</summary>
    internal string? LeftText => _leftRow.IsVisible ? _left.Text : null;

    internal Button OpenPageButton => _card.OpenPageButton;

    internal Button CancelButton => _card.CancelButton;

    internal SelectableTextBlock CodeText => _card.CodeText;

    internal bool IsSigningIn => _card.IsVisible;

    /// <summary>Somebody types an address or is in the browser for the sign-in: MatBiz must not end by itself now. Leaving the page asks nothing, both are quickly done again.</summary>
    public bool IsInUse => IsSigningIn || (AddressBox.Text ?? "").Trim() != ((_id is { } id ? ConnectionService.Find(id)?.ServerUrl : null) ?? _address);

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
            var progress = new Progress<MatDeviceStart>(start => _card.ShowCode(start.UserCode, start.VerificationUrl));
            await PageActions.RunAsync(_page, async () => connection = _id is { } id
                ? await ConnectionService.ReconnectAsync(id, AddressBox.Text ?? "", Ui.OpenExternal, progress, MayDiscardAsync, signingIn.Token)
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

    /// <summary>Somebody signed in with another account in the browser, and drafts of this one still wait. A page that was left meanwhile asks nobody: then the account stays.</summary>
    private Task<bool> MayDiscardAsync(int count) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        if (Ui.WindowOf(this) is not { } window)
        {
            return false;
        }

        window.Activate(); // the person is in the browser
        return await OutboxViews.AskToDropAllAsync(window, count, _id is { } id ? ConnectionService.Find(id)?.Host ?? "" : "", T("Verwerfen und wechseln", "Discard and switch"));
    });

    /// <summary>The snapshots: the card as it stands while the person is in the browser.</summary>
    internal void ShowSample(string address, MatDeviceStart start)
    {
        AddressBox.Text = address;
        ShowSignIn(true);
        _card.ShowCode(start.UserCode, start.VerificationUrl);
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
            AddressBox.Text = connection?.ServerUrl ?? _address;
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

        ShowLeft();
    }

    private async void ShowLeft()
    {
        var id = _id;
        var count = id is { } known ? await Task.Run(() => Outbox.CountLeft(known)) : 0;
        if (id != _id)
        {
            return;
        }

        _leftRow.IsVisible = count > 0 && !IsSigningIn;
        if (count > 0)
        {
            _left.Show(count == 1 ? T("1 Entwurf gehört zu einer Firma, in der du nicht mehr bist.", "1 draft belongs to a company you are no longer in.")
                : F("{0} Entwürfe gehören zu Firmen, in denen du nicht mehr bist.", "{0} drafts belong to companies you are no longer in.", count), InfoSeverity.Warning);
        }
    }

    private async Task DiscardLeftAsync()
    {
        if (_id is { } id)
        {
            await PageActions.RunAsync(_page, async () =>
            {
                if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Entwürfe verwerfen?", "Discard the drafts?"), T("Sie stehen nur auf diesem Computer und sind danach weg.", "They are only on this computer and are gone after that."),
                        T("Verwerfen", "Discard"), isDestructive: true))
                {
                    await Outbox.DiscardLeftAsync(id);
                }
            }, button: DiscardLeftButton);
        }
    }

    private void ShowSignIn(bool isSigningIn)
    {
        if (isSigningIn)
        {
            _card.Begin(T("MatBiz fragt den Server nach einem Code.", "MatBiz asks the server for a code."));
        }
        else
        {
            _card.End();
        }

        _facts.IsVisible = !isSigningIn && _id is not null;
        AddressBox.IsReadOnly = isSigningIn;
        _page.ShowTools(!isSigningIn);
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
            Ui.MainOf(this)?.Main.ShowConnections();
        }
    }
}
