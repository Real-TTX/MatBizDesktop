using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using MatBiz.Contracts.Client;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Pages;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>What the window shows of the sync: the dot at the company, the foot of the menu, the note on the page and the cache in the settings. The server is in memory (<see cref="FakeMatBiz"/>).</summary>
public sealed class SyncStateTests : IDisposable
{
    private const string Server = "https://biz.example.com";

    private readonly TestData _data = new();
    private readonly FakeMatBiz _biz = new();

    public void Dispose()
    {
        _data.Dispose();
        _biz.Dispose();
    }

    [AvaloniaFact]
    public async Task The_state_dot_and_the_foot_follow_the_sync_status()
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local));
        AppClock.Pin(now);
        var window = await TestData.WindowAsync();
        Assert.Equal(("", null), (window.SyncState.Text, window.SyncState.DotColour)); // no server: nothing to say about one

        SyncService.Start();
        var connection = await SignInAsync();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => window.SyncState.Text == "Verbunden mit biz.example.com\nAbgeglichen gerade eben");
        Assert.Equal(("Mat.Success", "Mat.Success"), (window.CompanySwitch.DotColour, window.SyncState.DotColour));
        Assert.Equal("Verbunden mit biz.example.com.", ToolTip.GetTip(window.CompanySwitch.Button));
        Assert.Null(Note(window));

        // the text counts on with the clock, no sync needed
        foreach (var (seconds, text) in new[] { (12, "Abgeglichen vor 12 Sekunden"), (75, "Abgeglichen vor 1 Minute"), (600, "Abgeglichen vor 10 Minuten"), (3700, "Abgeglichen heute, 09:47"), (-30, "Abgeglichen gerade eben") })
        {
            AppClock.Pin(now.AddSeconds(seconds));
            window.SyncState.Refresh();
            Assert.EndsWith("\n" + text, window.SyncState.Text);
        }

        // without the network: grey, readable, and it is no lost sign-in
        AppClock.Pin(now.AddSeconds(20));
        _biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => window.SyncState.Text == "Ohne Verbindung zu biz.example.com\nAbgeglichen vor 20 Sekunden");
        Assert.Equal(("Mat.TextFaint", "Mat.TextFaint"), (window.CompanySwitch.DotColour, window.SyncState.DotColour));
        Assert.Equal("Ohne Verbindung zu biz.example.com.", ToolTip.GetTip(window.CompanySwitch.Button));
        Assert.Equal("Offline lesbar – Schreiben braucht den Server", Note(window));
        Assert.Equal("Klangwerk HiFi GmbH", window.CompanySwitch.Text);
        Assert.Null(((TodayPage)window.CurrentPage!).ActionButton); // nothing to sign in again
        TestData.Keep(window, "sync-offline");

        _biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => window.SyncState.Text == "Verbunden mit biz.example.com\nAbgeglichen gerade eben");
        Assert.Equal(("Mat.Success", "Mat.Success"), (window.CompanySwitch.DotColour, window.SyncState.DotColour));
        Assert.Null(Note(window));

        // folded: the icon with its dot, the words are its tooltip
        window.ToggleSidebar();
        await TestData.SettleAsync();
        Assert.DoesNotContain(window.SyncState.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible);
        Assert.Contains(window.SyncState.GetVisualDescendants().OfType<Control>(), control => ToolTip.GetTip(control) as string == window.SyncState.Text);
        Assert.True(window.SyncState.Bounds.Width <= 68);
        TestData.Keep(window, "sync-folded");
        window.ToggleSidebar();

        // the server does not take the key any more
        _biz.RemoveDevice();
        Assert.False(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => window.SyncState.Text == "Nicht angemeldet bei biz.example.com");
        Assert.Equal(("Mat.Danger", "Mat.Danger"), (window.CompanySwitch.DotColour, window.SyncState.DotColour));
        Assert.Null(Note(window));

        await ConnectionService.DisconnectAsync(connection.Id);
        await TestData.UntilAsync(() => window.SyncState.Text.Length == 0);
        Assert.Null(window.CompanySwitch.DotColour);
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_long_name_of_a_server_fits_into_the_foot()
    {
        SyncService.Start();
        await SignInAsync("https://warenwirtschaft-der-niederlassung-nord.klangwerk-hifi.example.com");
        var window = await TestData.WindowAsync();
        window.Width = 860; // the narrow menu
        await TestData.UntilAsync(() => window.SyncState.Text.StartsWith("Verbunden mit warenwirtschaft", StringComparison.Ordinal));
        await TestData.SettleAsync();
        foreach (var text in window.SyncState.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible))
        {
            var right = text.TranslatePoint(new Point(text.Bounds.Width, 0), window.Menu)!.Value.X;
            Assert.True(right <= window.Menu.Bounds.Width - 8, $"{text.Text} ends at {right} of {window.Menu.Bounds.Width}");
        }

        TestData.Keep(window, "sync-long-host");
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_narrow_menu_says_how_long_ago_it_was()
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local));
        AppClock.Pin(now);
        SyncService.Start();
        await SignInAsync();
        var window = await TestData.WindowAsync();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => window.SyncState.Text.EndsWith("\nAbgeglichen gerade eben", StringComparison.Ordinal));
        foreach (var (width, seconds, text) in new[] { (860, 12, "Vor 12 Sekunden"), (860, 2700, "Vor 45 Minuten"), (860, 1, "Gerade eben"), (1320, 12, "Abgeglichen vor 12 Sekunden") })
        {
            AppClock.Pin(now.AddSeconds(seconds));
            window.Width = width;
            await TestData.SettleAsync();
            window.SyncState.Refresh();
            await TestData.SettleAsync();
            var shown = window.SyncState.GetVisualDescendants().OfType<TextBlock>().Last(block => block.IsEffectivelyVisible);
            Assert.Equal(text, shown.Text);
            Assert.False(shown.TextLayout.TextLines[0].HasCollapsed, $"{text} is cut off at {shown.Bounds.Width}");

            // all of it stands in the tooltip and is read out
            Assert.StartsWith("Verbunden mit biz.example.com\nAbgeglichen ", window.SyncState.Text, StringComparison.Ordinal);
            Assert.Contains(window.SyncState.GetVisualDescendants().OfType<Control>(), control => ToolTip.GetTip(control) as string == window.SyncState.Text);
            TestData.Keep(window, $"sync-{width}-{seconds}");
        }

        Close(window);
    }

    [AvaloniaFact]
    public async Task The_settings_rebuild_the_cache()
    {
        FakeNotes.Register();
        var note = _biz.Notes().AddOnServer("Eins");
        var window = await TestData.WindowAsync();
        window.ShowSettings(SettingsPage.AdvancedTab);
        await TestData.SettleAsync();
        var page = window.SettingsPage;
        Assert.False(page.CacheRow.IsVisible); // no company, no cache

        SyncService.Start();
        await SignInAsync();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => page.RebuildCacheButton.IsEffectivelyEnabled && page.CacheRow.Description?.EndsWith("KB", StringComparison.Ordinal) == true);
        var held = _biz.HoldCall("GET changes");
        page.RebuildCacheButton.Focus(NavigationMethod.Tab);
        WindowTests.Click(page.RebuildCacheButton);
        await TestData.UntilAsync(() => page.CacheSpinner.IsVisible && !page.RebuildCacheButton.IsEnabled);
        Assert.Equal([note], Cache.All<NoteDto>()); // readable until the answer is here
        held.SetResult();
        await TestData.UntilAsync(() => page.PageMessage.Text == "Der Cache ist neu aufgebaut." && page.RebuildCacheButton.IsEnabled);
        Assert.True(page.RebuildCacheButton.IsFocused); // the keyboard goes on where it was
        Assert.Equal("", _biz.CallsOf("GET changes")[^1].Query);
        Assert.False(page.CacheSpinner.IsVisible);

        // the server goes away in the middle: the cache stays
        held = _biz.HoldCall("GET changes");
        WindowTests.Click(page.RebuildCacheButton);
        await TestData.UntilAsync(() => page.CacheSpinner.IsVisible);
        held.SetException(new HttpRequestException(HttpRequestError.ConnectionError, "away"));
        await TestData.UntilAsync(() => page.PageMessage.Text == "Ohne Verbindung zum Server lässt sich der Cache nicht neu aufbauen.");
        Assert.False(page.RebuildCacheButton.IsEnabled);
        Assert.Equal([note], Cache.All<NoteDto>());
        TestData.Keep(window, "settings-cache");
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_foot_and_the_settings_say_that_the_cache_is_still_filled()
    {
        var window = await TestData.WindowAsync();
        window.ShowSettings(SettingsPage.AdvancedTab);
        var page = window.SettingsPage;
        SyncService.Start();
        await SignInAsync();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => page.RebuildCacheButton.IsEffectivelyEnabled);
        var answers = 0;
        _biz.ChangesInstead = since => new ChangesDto($"cursor {++answers}", HasMore: true, Full: since is null, []);
        WindowTests.Click(page.RebuildCacheButton);
        await TestData.UntilAsync(() => page.PageMessage.Text == "Der Cache wird noch gefüllt." && page.RebuildCacheButton.IsEnabled);
        _biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => window.SyncState.Text == "Ohne Verbindung zu biz.example.com\nNoch nicht vollständig");
        TestData.Keep(window, "sync-filling");
        Close(window);
    }

    [AvaloniaFact]
    public async Task A_cache_that_fails_can_be_rebuilt_in_the_settings()
    {
        FakeNotes.Register();
        _biz.Notes().AddOnServer("Eins");
        SyncService.Start();
        var connection = await SignInAsync();
        Assert.True(await SyncService.SyncNowAsync());
        await SyncService.StopAsync();
        var file = CacheStore.FileOf(connection.Id, SampleCompany.Id);
        using (var database = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file};Pooling=False"))
        {
            database.Open();
            using var command = database.CreateCommand();
            command.CommandText = "INSERT INTO Record VALUES ('sample', 'sample.note', 'no id', 9, '{}', 0, '')";
            command.ExecuteNonQuery();
        }

        var window = await TestData.WindowAsync();
        window.ShowSettings(SettingsPage.AdvancedTab);
        var page = window.SettingsPage;
        SyncService.Start();
        await TestData.UntilAsync(() => SyncService.Status.State == SyncState.Offline && page.RebuildCacheButton.IsEffectivelyEnabled);
        await TestData.UntilAsync(() => window.SyncState.Text.EndsWith("\nCache gestört", StringComparison.Ordinal));
        WindowTests.Click(page.RebuildCacheButton);
        await TestData.UntilAsync(() => page.PageMessage.Text == "Der Cache ist neu aufgebaut." && window.SyncState.Text.StartsWith("Verbunden mit", StringComparison.Ordinal));
        Assert.Equal("Eins", Assert.Single(Cache.All<NoteDto>()).Title);
        Close(window);
    }

    private static string? Note(MainWindow window) => window.GetVisualDescendants().OfType<OfflineNote>().SingleOrDefault()?.Text;

    private async Task<Connection> SignInAsync(string server = Server) =>
        Assert.IsType<Connection>(await ConnectionService.ConnectAsync(server, _ => { }, new Approval(_biz)));

    /// <summary>The person allows this computer as soon as the code is shown (Progress would come later, on the dispatcher).</summary>
    private sealed class Approval(FakeMatBiz biz) : IProgress<MatDeviceStart>
    {
        public void Report(MatDeviceStart value) => biz.Approve();
    }

    private static void Close(MainWindow window)
    {
        window.IsExiting = true;
        window.Close();
    }
}
