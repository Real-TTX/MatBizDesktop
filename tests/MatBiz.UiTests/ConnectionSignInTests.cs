using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MatDesktop;
using MatBiz.Contracts.Client;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Pages;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>"Verbindungen", the form of a server and the company in the title bar, as a person uses them, with a server in memory (<see cref="FakeMatBiz"/>). No browser opens.</summary>
public sealed class ConnectionSignInTests : IDisposable
{
    private const string Server = "https://biz.example.com";

    private readonly TestData _data = new();
    private readonly FakeMatBiz _biz = new();

    public void Dispose()
    {
        _biz.Dispose();
        _data.Dispose();
    }

    [AvaloniaFact]
    public async Task The_form_signs_in_in_the_browser_without_a_key()
    {
        var window = await TestData.WindowAsync();
        Assert.Equal("Server verbinden", window.CompanySwitch.Text);
        WindowTests.Click(((TodayPage)window.CurrentPage!).ActionButton!);
        await TestData.SettleAsync();
        var form = (ConnectionForm)window.CurrentPage!;
        Assert.Equal("Anmelden im Browser", Label(form.SignInButton));
        Assert.False(form.CheckButton.IsVisible || form.DisconnectButton.IsVisible || form.IsSigningIn);
        Assert.Single(form.GetVisualDescendants().OfType<TextBox>()); // the address, no field for a key, a name or a password

        // an address that is none is told at its field, before any call
        form.AddressBox.Text = "http://biz.example.com";
        WindowTests.Click(form.SignInButton);
        await TestData.UntilAsync(() => form.AddressError is not null);
        Assert.Equal("Diese Adresse braucht https.", form.AddressError);
        Assert.Empty(_biz.Calls);

        form.AddressBox.Text = "biz.example.com";
        WindowTests.Click(form.SignInButton);
        await TestData.UntilAsync(() => form.CodeText.Text == FakeMatBiz.UserCode);
        Assert.Null(form.AddressError);
        Assert.True(form.CodeText.IsEffectivelyVisible);
        Assert.Contains("Dein Code", TextsOf(window));
        Assert.Equal([$"{Server}/Account/Devices/Link?code=WXYZ-1234"], _data.Opened);
        Assert.True(form.AddressBox.IsReadOnly);
        Assert.False(form.SignInButton.IsEffectivelyVisible);
        WindowTests.Click(form.OpenPageButton); // the browser was closed: once more
        Assert.Equal(2, _data.Opened.Count);
        TestData.Keep(window, "sign-in-waiting");

        _biz.Approve();
        await TestData.UntilAsync(() => !form.IsSigningIn && form.Message.HasMessage);
        Assert.Equal("Neu verbinden", Label(form.SignInButton));
        Assert.Equal("Verbunden mit biz.example.com.", form.Message.Text);
        Assert.Equal(MatInfoSeverity.Success, form.Message.Severity);
        Assert.True(form.CheckButton.IsVisible && form.DisconnectButton.IsVisible);
        Assert.Equal((Server, false), (form.AddressBox.Text, form.AddressBox.IsReadOnly));
        Assert.Contains("anna@klangwerk.example", TextsOf(window));
        Assert.Equal("Klangwerk HiFi GmbH", window.CompanySwitch.Text);
        Assert.Equal("Mat.Success", window.CompanySwitch.DotColour);
        Assert.DoesNotContain(TextsOf(window), text => text.Contains("mbz_", StringComparison.Ordinal));
        TestData.Keep(window, "sign-in-done");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_refused_sign_in_says_so_at_the_address_and_cancelling_or_leaving_ends_it()
    {
        var window = await TestData.WindowAsync();
        window.ShowConnection(null);
        var form = (ConnectionForm)window.CurrentPage!;
        form.AddressBox.Text = Server;
        var signIn = form.SignInAsync();
        await TestData.UntilAsync(() => form.CodeText.Text == FakeMatBiz.UserCode);
        _biz.Deny();
        await signIn;
        await TestData.SettleAsync();
        Assert.Equal("Du hast diesen Computer im Browser abgelehnt.", form.AddressError);
        Assert.False(form.IsSigningIn);
        Assert.Equal(Server, form.AddressBox.Text); // typed once is enough

        signIn = form.SignInAsync();
        await TestData.UntilAsync(() => form.CodeText.Text == FakeMatBiz.UserCode);
        WindowTests.Click(form.CancelButton);
        await signIn;
        Assert.Null(form.AddressError);
        Assert.False(form.IsSigningIn || form.Message.HasMessage);

        // leaving the page: allowed too late, nothing is connected
        signIn = form.SignInAsync();
        await TestData.UntilAsync(() => form.CodeText.Text == FakeMatBiz.UserCode);
        window.ShowToday();
        await signIn;
        _biz.Approve();
        await TestData.SettleAsync();
        Assert.Empty(ConnectionService.List());
        Assert.Equal("Server verbinden", window.CompanySwitch.Text);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_title_bar_names_the_company_and_switches_it()
    {
        var connection = await ConnectAsync();
        var window = await TestData.WindowAsync();
        var bar = window.CompanySwitch;
        Assert.Equal(("Klangwerk HiFi GmbH", true, "Mat.Success"), (bar.Text, bar.HasArrow, bar.DotColour));
        Assert.Equal("Verbunden mit biz.example.com.", ToolTip.GetTip(bar.Button)); // never the colour alone

        var changes = 0;
        void Count(object? sender, EventArgs e) => Interlocked.Increment(ref changes);
        Session.Changed += Count;
        WindowTests.Click(bar.Button);
        await TestData.SettleAsync();
        var items = bar.Menu!.Items.OfType<MenuItem>().ToList();
        Assert.Equal(["Alpenklang Handels GmbH", "Klangwerk HiFi GmbH"], items.Select(item => (string)item.Header!));
        Assert.Equal([0, 1], items.Select(item => ((MatIcon)item.Icon!).Opacity)); // the check marks the one of now
        TestData.Keep(TopLevel.GetTopLevel(items[0])!, "company-menu");
        items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        bar.Menu!.Hide(); // as the menu does itself after a real click
        await TestData.UntilAsync(() => bar.Text == "Alpenklang Handels GmbH");
        await TestData.SettleAsync();
        Session.Changed -= Count;
        Assert.Equal(1, changes);
        Assert.Equal(SampleCompany.OtherId, ConnectionService.Find(connection.Id)!.CompanyId);
        Assert.Equal(SampleCompany.OtherId.ToString("D"), _biz.LastCompanyHeader);

        // with one company there is nothing to choose: no arrow, the click leads to the connection
        _biz.Companies = [new MeCompanyChoiceDto(SampleCompany.OtherId, "Alpenklang Handels GmbH")];
        await Session.RefreshAsync();
        await TestData.SettleAsync();
        Assert.False(bar.HasArrow);
        WindowTests.Click(bar.Button);
        await TestData.SettleAsync();
        Assert.IsType<ConnectionForm>(window.CurrentPage);
        Assert.Null(bar.Menu);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_company_stands_in_the_middle_of_the_window_on_every_system()
    {
        _biz.Companies = [new MeCompanyChoiceDto(SampleCompany.Id, "Klangwerk HiFi und Veranstaltungstechnik Gesellschaft mit beschränkter Haftung"), new MeCompanyChoiceDto(SampleCompany.OtherId, "Alpenklang")];
        await ConnectAsync();
        var window = await TestData.WindowAsync();
        Rect Place(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        foreach (var width in new[] { window.Width, window.MinWidth })
        {
            window.Width = width;
            for (var round = 0; round < 4; round++)
            {
                window.ToggleSidebar();
                window.TitleBar.ShowCaptionButtons = round >= 2; // Windows has them, macOS does not: what stands beside the company never moves it
                await TestData.SettleAsync();
                var company = Place(window.CompanySwitch.Button);
                Assert.Equal(width / 2, company.Center.X, 1.0);
                Assert.Equal(Place(window.TitleBar.WordMark!).Center.Y, company.Center.Y, 2.0);

                // also a long name leaves the word mark at the left and the caption buttons at the right alone (macOS has none there, its traffic lights push the word mark)
                Assert.True(company.Left > Place(window.TitleBar.WordMark!).Right, $"{width}: the company covers the word mark");
                Assert.All(window.TitleBar.CaptionButtons.Where(button => button.IsEffectivelyVisible), button => Assert.True(company.Right < Place(button).Left, $"{width}: the company covers a caption button"));
            }
        }

        TestData.Keep(window, "company-long-name-small");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_connections_page_uses_the_fixed_words()
    {
        var window = await TestData.WindowAsync();
        Assert.Equal(["Heute", "Verbindungen", "Einstellungen"], window.Menu.Entries.Select(entry => entry.Label));
        WindowTests.Click(window.Menu.Find("connections")!);
        await TestData.SettleAsync();
        var page = (ConnectionsPage)window.CurrentPage!;
        Assert.True(page.EmptyButton.IsEffectivelyVisible);
        Assert.False(page.ConnectButton.IsEffectivelyVisible);
        var words = new HashSet<string>(TextsOf(window));

        await ConnectAsync();
        await TestData.SettleAsync();
        Assert.False(page.EmptyButton.IsEffectivelyVisible);
        words.UnionWith(TextsOf(window));
        Assert.Contains("biz.example.com", words);
        Assert.Contains(words, word => word.StartsWith("Heute, ", StringComparison.Ordinal));
        page.List.Table.List.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = page.List.Table.List });
        await TestData.SettleAsync();
        words.UnionWith(TextsOf(window));
        window.ShowConnection(null);
        await TestData.SettleAsync();
        words.UnionWith(TextsOf(window));
        window.ShowCloud();
        await TestData.SettleAsync();
        words.UnionWith(TextsOf(window));
        Assert.Superset(new HashSet<string> { "MatCloud", "Mit MatCloud verbinden", "Verbindungen", "Server", "Server verbinden", "Anmelden im Browser", "Prüfen", "Neu verbinden", "Trennen", "E-Mail", "Adresse", "Verbunden" }, words);
        WindowTests.Close(window);

        // and the words the family does not use stand in no text of the program
        var wrong = new Regex("\"[^\"\\n]*\\b(Entfernen|Abmelden|Benutzername|Bibliothek(en)?)\\b[^\"\\n]*\"");
        var offenders = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src"), "*.*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".axaml" or ".json")
            .Where(file => !Path.GetRelativePath(Repository.Root, file).Split(Path.DirectorySeparatorChar).Any(folder => folder is "MatDesktop" or "MatCloud" or "obj" or "bin"))
            .SelectMany(file => wrong.Matches(File.ReadAllText(file)).Select(match => $"{Path.GetFileName(file)}: {match.Value}"));
        Assert.Empty(offenders);
    }

    [AvaloniaFact]
    public async Task A_computer_the_server_removed_is_shown_as_lost_and_signs_in_again()
    {
        var connection = await ConnectAsync();
        var window = await TestData.WindowAsync();
        window.ShowConnection(connection.Id);
        await TestData.SettleAsync();
        var form = (ConnectionForm)window.CurrentPage!;
        _biz.RemoveDevice();
        form.CheckButton.Focus(NavigationMethod.Tab);
        WindowTests.Click(form.CheckButton);
        await TestData.UntilAsync(() => form.Message.HasMessage && form.CheckButton.IsEnabled);
        Assert.True(form.CheckButton.IsFocused); // it was off while it asked: the keyboard is back
        Assert.Equal(("Dieser Computer ist am Server nicht mehr angemeldet.", MatInfoSeverity.Warning), (form.Message.Text, form.Message.Severity));
        Assert.Contains("Nicht angemeldet", TextsOf(window));
        Assert.Equal(("Klangwerk HiFi GmbH", "Mat.Danger", false), (window.CompanySwitch.Text, window.CompanySwitch.DotColour, window.CompanySwitch.HasArrow));
        TestData.Keep(window, "connection-lost");

        window.ShowToday();
        await TestData.SettleAsync();
        var button = ((TodayPage)window.CurrentPage!).ActionButton!;
        Assert.Equal("Neu verbinden", Label(button));
        WindowTests.Click(button);
        await TestData.SettleAsync();
        form = (ConnectionForm)window.CurrentPage!;
        WindowTests.Click(form.SignInButton);
        await TestData.UntilAsync(() => form.CodeText.Text == FakeMatBiz.UserCode);
        _biz.Approve();
        await TestData.UntilAsync(() => !form.IsSigningIn && form.Message.HasMessage);
        Assert.Equal("Verbunden mit biz.example.com.", form.Message.Text);
        Assert.Equal("Mat.Success", window.CompanySwitch.DotColour);

        // "Prüfen" with a server that does not answer: at the address, and the connection stays what it was
        _biz.IsReachable = false;
        WindowTests.Click(form.CheckButton);
        await TestData.UntilAsync(() => form.AddressError is not null);
        Assert.Equal("Der Server ist unter dieser Adresse nicht erreichbar.", form.AddressError);
        Assert.Equal(ConnectionState.Connected, ConnectionService.Find(connection.Id)!.State);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Disconnecting_asks_and_asks_again_when_the_server_does_not_answer()
    {
        var connection = await ConnectAsync();
        var window = await TestData.WindowAsync();
        window.ShowConnection(connection.Id);
        await TestData.SettleAsync();
        var form = (ConnectionForm)window.CurrentPage!;
        WindowTests.Click(form.DisconnectButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Null(ConfirmDialog.Current!.LinkButton);
        ConfirmDialog.Current.Answer(false);
        await TestData.SettleAsync();
        Assert.Single(ConnectionService.List());
        Assert.DoesNotContain(_biz.Calls, call => call.Name == "DELETE device");

        _biz.IsReachable = false;
        WindowTests.Click(form.DisconnectButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        ConfirmDialog.Current!.Answer(true);
        await TestData.UntilAsync(() => ConfirmDialog.Current is { LinkButton: not null });
        var question = ConfirmDialog.Current!;
        Assert.Equal("Der Server hat das nicht bestätigt: Dort bleibt dieser Computer unter „Verbundene Geräte“ stehen, bis du ihn dort trennst.", question.Message);
        WindowTests.Click(question.LinkButton!);
        await TestData.SettleAsync();
        Assert.Equal($"{Server}/Account/Devices", _data.Opened[^1]);
        Assert.Same(question, ConfirmDialog.Current); // the page answers nothing
        TestData.Keep(question, "disconnect-only-here");
        question.Answer(false);
        await TestData.SettleAsync();
        Assert.Single(ConnectionService.List());

        _biz.IsReachable = true;
        WindowTests.Click(form.DisconnectButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        ConfirmDialog.Current!.Answer(true);
        await TestData.UntilAsync(() => window.CurrentPage is ConnectionsPage);
        Assert.Empty(ConnectionService.List());
        Assert.Empty(_biz.ValidKeys);
        Assert.Equal("Server verbinden", window.CompanySwitch.Text);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_list_opens_another_server_and_the_title_bar_follows()
    {
        await ConnectAsync();
        _biz.Companies = [new MeCompanyChoiceDto(SampleCompany.Id, "Zweite GmbH")];
        await ConnectAsync("https://erp.example.org");
        var window = await TestData.WindowAsync();
        Assert.Equal("Zweite GmbH", window.CompanySwitch.Text);
        window.ShowConnections();
        await TestData.SettleAsync();
        var page = (ConnectionsPage)window.CurrentPage!;
        page.List.Table.SelectedItem = page.List.Matching[0];
        await TestData.SettleAsync();
        Assert.True(page.OpenButton.IsEffectivelyVisible && page.OpenButton.IsEnabled);
        _biz.Companies = [new MeCompanyChoiceDto(SampleCompany.Id, "Erste GmbH")];
        WindowTests.Click(page.OpenButton);
        await TestData.UntilAsync(() => window.CompanySwitch.Text == "Erste GmbH");
        await TestData.SettleAsync();
        Assert.Equal("biz.example.com", ConnectionService.Current!.Host);
        Assert.False(page.OpenButton.IsEnabled); // it is the open one now
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task MatBiz_asks_again_when_the_answer_is_a_quarter_of_an_hour_old()
    {
        var start = new DateTimeOffset(2026, 12, 14, 8, 47, 0, TimeSpan.Zero);
        AppClock.Pin(start);
        await SessionCoordinator.RefreshIfDueAsync(); // nothing is open
        await ConnectAsync();
        var calls = _biz.Calls.Count;
        AppClock.Pin(start.AddMinutes(14));
        await SessionCoordinator.RefreshIfDueAsync();
        Assert.Equal(calls, _biz.Calls.Count);
        AppClock.Pin(start.AddMinutes(15));
        await SessionCoordinator.RefreshIfDueAsync();
        Assert.Equal(calls + 1, _biz.Calls.Count);
        _biz.IsReachable = false;
        AppClock.Pin(start.AddMinutes(30));
        await SessionCoordinator.RefreshIfDueAsync(); // no error for anybody
        Assert.NotNull(Session.Me);
    }

    private async Task<Connection> ConnectAsync(string server = Server) =>
        (await ConnectionService.ConnectAsync(server, _ => _biz.Approve()))!;

    private static string Label(Button button) => ((MatIconLabel)button.Content!).Text;

    private static List<string> TextsOf(Control root) => [.. root.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible).Select(block => block.Text ?? "")];
}
