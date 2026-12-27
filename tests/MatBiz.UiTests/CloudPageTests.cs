using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Pages;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>MatCloud in the window: the section below the connections, the page of the sign-in, and the servers of the other computers, which are offered and never connect by themselves.</summary>
public sealed class CloudPageTests : IDisposable
{
    private const string Entry = "0198c1a0-0000-7000-8000-000000000101";

    private static readonly DateTimeOffset Yesterday = new(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly FakeMatBiz _biz = new();

    public void Dispose()
    {
        _biz.Dispose();
        _cloud.Dispose();
        _data.Dispose();
    }

    [AvaloniaFact]
    public async Task The_connections_page_offers_a_server_from_MatCloud_and_signs_in_there()
    {
        _cloud.Put("servers", Entry, """{"serverUrl":"https://biz.example.com","serverName":"MatBiz","companyName":"Klangwerk HiFi GmbH"}""", Yesterday);
        var window = await TestData.WindowAsync();
        window.ShowConnections();
        await TestData.SettleAsync();
        var page = (ConnectionsPage)window.CurrentPage!;
        Assert.Empty(page.Cloud.SignInButtons);
        Assert.Equal("Mit MatCloud verbinden", Label(page.Cloud.ActionButton));
        Assert.DoesNotContain("Server aus MatCloud", TextsOf(window));
        await SignInAtTheCloud(window, page.Cloud.ActionButton);

        window.ShowConnections();
        await TestData.UntilAsync(() => page.Cloud.SignInButtons.Count == 1);
        Assert.Superset(new HashSet<string> { "Server aus MatCloud", "Klangwerk HiFi GmbH", "biz.example.com", "Anmelden im Browser", "Angemeldet als anna@klangwerk.example." }, TextsOf(window).ToHashSet());
        Assert.Empty(ConnectionService.List()); // offered, and nothing more
        Assert.Empty(_biz.Calls);
        TestData.Keep(window, "cloud-offered");

        // one click: the form with the address, the browser is open and the code stands there
        WindowTests.Click(page.Cloud.SignInButtons[0]);
        var form = (ConnectionForm)window.CurrentPage!;
        await TestData.UntilAsync(() => form.CodeText.Text == FakeMatBiz.UserCode);
        Assert.Equal("https://biz.example.com", form.AddressBox.Text);
        Assert.Equal("https://biz.example.com/Account/Devices/Link?code=WXYZ-1234", _data.Opened[^1]);
        Assert.True(window.IsInUse);

        // cancelled, the address is still there and nobody typed it
        WindowTests.Click(form.CancelButton);
        await TestData.UntilAsync(() => !form.IsSigningIn);
        Assert.False(window.IsInUse);
        WindowTests.Click(form.SignInButton);
        await TestData.UntilAsync(() => form.CodeText.Text == FakeMatBiz.UserCode);
        _biz.Approve();
        await TestData.UntilAsync(() => !form.IsSigningIn && form.Message.HasMessage);
        Assert.Equal("https://biz.example.com", Assert.Single(ConnectionService.List()).ServerUrl);
        window.ShowConnections();
        await TestData.UntilAsync(() => page.Cloud.SignInButtons.Count == 0);
        Assert.DoesNotContain("Server aus MatCloud", TextsOf(window));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_form_begins_with_matcloud_info_and_shows_checks_and_disconnects_the_account()
    {
        var window = await TestData.WindowAsync();
        window.ShowCloud();
        await TestData.SettleAsync();
        var form = (CloudForm)window.CurrentPage!;
        Assert.Equal("https://matcloud.info", form.AddressBox.Text);
        Assert.Single(form.GetVisualDescendants().OfType<TextBox>()); // no field for a name or a password
        Assert.False(form.CheckButton.IsVisible || form.DisconnectButton.IsVisible || window.IsInUse);

        // an address that is none is told at its field, before any call
        form.AddressBox.Text = "http://cloud.example.com";
        Assert.True(window.IsInUse);
        WindowTests.Click(form.SignInButton);
        await TestData.UntilAsync(() => form.AddressError is not null);
        Assert.Equal("Diese Adresse braucht https.", form.AddressError);
        Assert.Empty(_cloud.Calls);

        form.AddressBox.Text = "cloud.example.com";
        WindowTests.Click(form.SignInButton);
        await TestData.UntilAsync(() => form.Card.CodeText.Text == FakeCloud.Code);
        Assert.Equal(["https://cloud.example.com/Connect?code=ABCD-EFGH"], _data.Opened);
        Assert.True(form.Card.CodeText.IsEffectivelyVisible && form.AddressBox.IsReadOnly && window.IsInUse);
        Assert.False(form.SignInButton.IsEffectivelyVisible);
        WindowTests.Click(form.Card.OpenPageButton);
        Assert.Equal(2, _data.Opened.Count);
        _cloud.Approve();
        await TestData.UntilAsync(() => !form.IsSigningIn && form.Message.HasMessage);
        Assert.Equal(("Angemeldet als anna@klangwerk.example.", MatInfoSeverity.Success), (form.Message.Text, form.Message.Severity));
        Assert.Contains("Anna Berger · anna@klangwerk.example", TextsOf(window));
        Assert.Equal("Neu verbinden", Label(form.SignInButton));
        Assert.DoesNotContain(TextsOf(window), text => text.Contains(FakeCloud.KeyStart, StringComparison.Ordinal));

        // no network: a sentence at the address, and still signed in
        _cloud.IsReachable = false;
        WindowTests.Click(form.CheckButton);
        await TestData.UntilAsync(() => form.AddressError is not null && form.CheckButton.IsEnabled);
        Assert.Equal("MatCloud ist unter dieser Adresse nicht erreichbar.", form.AddressError);
        Assert.Contains("Verbunden", TextsOf(window));

        // MatCloud cannot confirm the end: the person decides
        WindowTests.Click(form.DisconnectButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        ConfirmDialog.Current!.Answer(true);
        await TestData.UntilAsync(() => ConfirmDialog.Current is { LinkButton: not null });
        ConfirmDialog.Current!.Answer(false);
        await TestData.UntilAsync(() => ConfirmDialog.Current is null && form.DisconnectButton.IsEnabled);
        Assert.True(CloudService.IsConnected);

        _cloud.IsReachable = true;
        WindowTests.Click(form.DisconnectButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        ConfirmDialog.Current!.Answer(true);
        await TestData.UntilAsync(() => window.CurrentPage is ConnectionsPage);
        Assert.Null(CloudService.Account);
        Assert.Empty(_cloud.Devices);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_refused_or_left_sign_in_at_MatCloud_connects_nothing()
    {
        var window = await TestData.WindowAsync();
        window.ShowCloud();
        var form = (CloudForm)window.CurrentPage!;
        form.AddressBox.Text = FakeCloud.Server;
        var signIn = form.SignInAsync();
        await TestData.UntilAsync(() => form.Card.CodeText.Text == FakeCloud.Code);
        _cloud.Deny();
        await signIn;
        Assert.Equal("Du hast diesen Computer im Browser abgelehnt.", form.AddressError);

        signIn = form.SignInAsync();
        await TestData.UntilAsync(() => form.Card.CodeText.Text == FakeCloud.Code);
        WindowTests.Click(form.Card.CancelButton);
        await signIn;
        Assert.False(form.IsSigningIn || form.Message.HasMessage || form.AddressError is not null);

        signIn = form.SignInAsync();
        await TestData.UntilAsync(() => form.Card.CodeText.Text == FakeCloud.Code);
        window.ShowToday();
        await signIn;
        _cloud.Approve();
        await TestData.SettleAsync();
        Assert.Null(CloudService.Account);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_removed_computer_and_a_switched_off_app_are_told_where_MatCloud_stands()
    {
        var window = await TestData.WindowAsync();
        window.ShowConnections();
        await TestData.SettleAsync();
        var page = (ConnectionsPage)window.CurrentPage!;
        await SignInAtTheCloud(window, page.Cloud.ActionButton);
        var form = (CloudForm)window.CurrentPage!;
        _cloud.IsSwitchedOff = true;
        WindowTests.Click(form.CheckButton);
        await TestData.UntilAsync(() => form.CheckButton.IsEnabled && form.Message.HasMessage);
        Assert.Equal((FakeCloud.SwitchedOffWords, MatInfoSeverity.Warning), (form.Message.Text, form.Message.Severity)); // word for word
        Assert.Contains("Ausgeschaltet", TextsOf(window));

        _cloud.IsSwitchedOff = false;
        _cloud.RemoveDevices();
        WindowTests.Click(form.CheckButton);
        await TestData.UntilAsync(() => !form.CheckButton.IsVisible);
        Assert.Equal("Dieser Computer ist bei MatCloud nicht mehr angemeldet.", form.Message.Text);
        Assert.Equal("Neu verbinden", Label(form.SignInButton));
        window.ShowConnections();
        await TestData.SettleAsync();
        Assert.Equal(("Dieser Computer ist bei MatCloud nicht mehr angemeldet.", "Neu verbinden"), (page.Cloud.Sentence, Label(page.Cloud.ActionButton)));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Today_suggests_the_one_server_MatCloud_knows()
    {
        var window = await TestData.WindowAsync();
        var today = (TodayPage)window.CurrentPage!;
        Assert.Equal("Server verbinden", Label(today.ActionButton!));
        CloudService.ShowSample(SampleCompany.Cloud, SampleCompany.OfferedServers);
        await TestData.SettleAsync();
        Assert.Contains("Deine MatCloud kennt 2 Server.", TextsOf(window));
        WindowTests.Click(today.ActionButton!);
        Assert.IsType<ConnectionsPage>(window.CurrentPage);

        window.ShowToday();
        CloudService.ShowSample(SampleCompany.Cloud, SampleCompany.OfferedServers[0] with { ServerUrl = "https://biz.example.com" });
        await TestData.SettleAsync();
        Assert.Contains("Diesen Server kennt deine MatCloud: biz.example.com", TextsOf(window));
        Assert.Empty(_biz.Calls);
        WindowTests.Click(today.ActionButton!);
        var form = (ConnectionForm)window.CurrentPage!;
        await TestData.UntilAsync(() => form.CodeText.Text == FakeMatBiz.UserCode);
        Assert.Equal("https://biz.example.com", form.AddressBox.Text);
        window.ShowToday(); // left: the sign-in ends
        await TestData.SettleAsync();
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_section_leaves_room_for_the_servers_in_the_smallest_window()
    {
        Session.OpenSample();
        CloudService.ShowSample(SampleCompany.Cloud, [.. SampleCompany.OfferedServers, SampleCompany.OfferedServers[0] with { Id = Guid.NewGuid(), ServerUrl = "https://third.example.com" }]);
        var window = await TestData.WindowAsync();
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        window.ShowConnections();
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Avalonia.Application.Current!.RequestedThemeVariant = theme;
            await TestData.SettleAsync();
            var page = (ConnectionsPage)window.CurrentPage!;
            Assert.True(page.List.Table.Bounds.Height >= 120, $"The table has only {page.List.Table.Bounds.Height}"); // its head and a row at least
            Assert.Equal(3, page.Cloud.SignInButtons.Count);
            TestData.Keep(window, $"small-connections-{theme}");
            window.ShowCloud();
            await TestData.SettleAsync();
            TestData.Keep(window, $"small-cloud-{theme}");
            window.ShowConnections();
        }

        Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_first_server_can_be_connected_above_the_section_in_a_small_window()
    {
        CloudService.ShowSample(SampleCompany.Cloud, [.. SampleCompany.OfferedServers, SampleCompany.OfferedServers[0] with { Id = Guid.NewGuid(), ServerUrl = "https://third.example.com" }]);
        var window = await TestData.WindowAsync();
        window.ShowConnections();
        var page = (ConnectionsPage)window.CurrentPage!;
        foreach (var (width, height) in new[] { (window.MinWidth, window.MinHeight), (960, 600), (1093, 614), (1320, 860) })
        {
            (window.Width, window.Height) = (width, height);
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Avalonia.Application.Current!.RequestedThemeVariant = theme;
                await TestData.SettleAsync();
                TestData.Keep(window, $"first-connections-{width}x{height}-{theme}");
                var end = page.EmptyButton.TranslatePoint(new Avalonia.Point(0, page.EmptyButton.Bounds.Height), window)!.Value.Y;
                var start = page.Cloud.TranslatePoint(default, window)!.Value.Y;
                Assert.True(end + 8 <= start, $"{width} x {height}: the button ends at {end}, the section begins at {start}");
                Assert.True(page.EmptyButton.IsEffectivelyVisible);
            }
        }

        Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        WindowTests.Close(window);
    }

    private async Task SignInAtTheCloud(MainWindow window, Button button)
    {
        WindowTests.Click(button);
        await TestData.SettleAsync();
        var form = (CloudForm)window.CurrentPage!;
        form.AddressBox.Text = FakeCloud.Server;
        WindowTests.Click(form.SignInButton);
        await TestData.UntilAsync(() => form.Card.CodeText.Text == FakeCloud.Code);
        _cloud.Approve();
        await TestData.UntilAsync(() => !form.IsSigningIn && form.Message.HasMessage);
        await ServerDirectory.SettledAsync();
    }

    private static string? Label(Button button) => ((MatIconLabel)button.Content!).Text;

    private static List<string> TextsOf(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? "")];
}
