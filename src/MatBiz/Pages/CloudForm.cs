using Avalonia.Controls;
using MatDesktop;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Pages;

/// <summary>
/// "MatCloud": the address (the one of matcloud.info stands there) and "Anmelden im Browser"; once signed in the account, "Prüfen" and "Trennen". It brings the servers of the person's other
/// computers and changes no connection. Leaving the page cancels a sign-in.
/// </summary>
public sealed class CloudForm : UserControl, ISignInPage
{
    private readonly MatPage _page = new("MatCloud");
    private readonly MatFormFields _fields = new();
    private readonly MatFacts _facts = new();
    private readonly SignInCard _card;
    private CancellationTokenSource? _signingIn;

    public CloudForm()
    {
        SignInButton.Click += async (_, _) => await SignInAsync();
        CheckButton.Click += async (_, _) => await CheckAsync();
        BackButton.Click += (_, _) => Ui.MainOf(this)?.Main.ShowConnections();
        DisconnectButton.Click += async (_, _) => await DisconnectAsync();
        DisconnectButton.Themed("MatButton.Danger");
        _card = new SignInCard(() => _signingIn?.Cancel());
        _page.Body = MatPage.FormBody(new StackPanel { Spacing = 20, Children = { _fields.Add(CloudService.AddressField, "Server", AddressBox), _facts, _card } });
        _page.SetFooter(MatPage.FormActions(SignInButton, BackButton, DisconnectButton, CheckButton));
        Content = _page;

        AddressBox.Text = StoredAddress;
        Load();
        Ui.WhileShown(this, () => CloudService.StatusChanged += OnChanged, () =>
        {
            CloudService.StatusChanged -= OnChanged;
            _signingIn?.Cancel(); // the page is left: nobody waits for the browser any more
        }, Load);
    }

    public bool IsInUse => IsSigningIn || (AddressBox.Text ?? "").Trim() != StoredAddress;

    internal TextBox AddressBox { get; } = new() { Watermark = CloudService.DefaultServer };

    internal Button SignInButton { get; } = new() { Content = new MatIconLabel(), IsDefault = true };

    internal Button CheckButton { get; } = new() { Content = new MatIconLabel("refresh", T("Prüfen", "Check")) };

    internal Button BackButton { get; } = new() { Content = new MatIconLabel("back", T("Zurück", "Back")) };

    internal Button DisconnectButton { get; } = new() { Content = new MatIconLabel("logout", T("Trennen", "Disconnect")) };

    internal SignInCard Card => _card;

    internal bool IsSigningIn => _card.IsVisible;

    internal MatInfoBar Message => _page.Message;

    internal string? AddressError => _fields.Find(CloudService.AddressField)?.Error;

    private static string StoredAddress => CloudService.Account?.ServerUrl ?? CloudService.DefaultServer;

    /// <summary>"Anmelden im Browser" and "Neu verbinden".</summary>
    internal async Task SignInAsync()
    {
        if (_signingIn is not null)
        {
            return;
        }

        using var signingIn = _signingIn = new CancellationTokenSource();
        CloudAccount? account = null;
        ShowSignIn(true);
        try
        {
            var progress = new Progress<CloudCode>(code => _card.ShowCode(code.Code, code.VerificationUrl));
            await PageActions.RunAsync(_page, async () => account = await CloudService.ConnectInBrowserAsync(AddressBox.Text ?? "", Ui.OpenExternal, progress, signingIn.Token), fields: _fields);
        }
        finally
        {
            _signingIn = null;
            ShowSignIn(false);
        }

        if (account is not null)
        {
            AddressBox.Text = account.ServerUrl;
            Load();
            _page.Message.Show(CloudViews.Sentence(account), MatInfoSeverity.Success);
        }
    }

    /// <summary>The snapshots: the card as it stands while the person is in the browser.</summary>
    internal void ShowSample(CloudCode code)
    {
        ShowSignIn(true);
        _card.ShowCode(code.Code, code.VerificationUrl);
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Load);

    /// <summary>Shows the account as it is stored; the address is left alone, somebody may be typing one.</summary>
    private void Load()
    {
        var account = CloudService.Account;
        _facts.IsVisible = account is not null && !IsSigningIn;
        _facts.Facts = account is null
            ? []
            :
            [
                new MatFact(T("Konto", "Account"), account.DisplayName.Length > 0 && account.DisplayName != account.UserName ? $"{account.DisplayName} · {account.UserName}" : account.UserName),
                new MatFact(T("Zustand", "State"), CloudViews.Word(account.State)),
                new MatFact(T("Geprüft", "Checked"), Formats.When(account.CheckedAt)),
            ];

        var label = (MatIconLabel)SignInButton.Content!;
        (label.Icon, label.Text) = ("globe", account is null ? T("Anmelden im Browser", "Sign in in the browser") : T("Neu verbinden", "Reconnect"));
        if (account is { State: CloudState.Connected or CloudState.SwitchedOff })
        {
            SignInButton.ClearValue(ThemeProperty); // the key works, a new one helps nothing
        }
        else
        {
            SignInButton.Themed("MatButton.Primary");
        }

        CheckButton.IsVisible = account is { State: not CloudState.Lost };
        DisconnectButton.IsVisible = account is not null;
        if (account is not null && account.State != CloudState.Connected && !IsSigningIn)
        {
            _page.Message.Show(CloudViews.Sentence(account), MatInfoSeverity.Warning);
        }
    }

    private void ShowSignIn(bool isSigningIn)
    {
        if (isSigningIn)
        {
            _card.Begin(T("MatBiz fragt MatCloud nach einem Code.", "MatBiz asks MatCloud for a code."));
        }
        else
        {
            _card.End();
        }

        _facts.IsVisible = !isSigningIn && CloudService.Account is not null;
        AddressBox.IsReadOnly = isSigningIn;
        _page.ShowTools(!isSigningIn);
    }

    private async Task CheckAsync()
    {
        CloudAccount? account = null;
        AddressBox.Text = StoredAddress; // the sign-in is checked, not what stands in the field
        await PageActions.RunAsync(_page, async () => account = await CloudService.CheckAsync(), fields: _fields, button: CheckButton);
        Load();
        if (account is { State: CloudState.Connected })
        {
            _page.Message.Show(CloudViews.Sentence(account), MatInfoSeverity.Success);
        }
    }

    private async Task DisconnectAsync()
    {
        if (CloudService.Account is { } account
            && await PageActions.RunAsync(_page, () => CloudViews.DisconnectAsync(Ui.WindowOf(this), account), button: DisconnectButton)
            && CloudService.Account is null)
        {
            Ui.MainOf(this)?.Main.ShowConnections();
        }
    }
}
