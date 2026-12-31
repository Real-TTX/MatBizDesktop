using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Headless.XUnit;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Pages;

namespace MatBiz.UiTests;

/// <summary>Einstellungen › Updates and the check in the background, with a channel that holds build 7 for an installed build 5. Nothing is really started.</summary>
public sealed class UpdateTests : IDisposable
{
    private const int NewBuild = 7;

    private readonly TestData _data = new();
    private readonly Channel _channel = new();
    private readonly IDisposable _http;

    public UpdateTests()
    {
        AppInfo.Pin("0.1.5", "release", buildNumber: 5);
        _http = UpdateService.UseHttpHandlerForTests(_channel);
    }

    public void Dispose()
    {
        _http.Dispose();
        _data.Dispose();
    }

    [AvaloniaFact]
    public async Task An_update_Windows_refuses_is_said_on_the_page_and_can_be_tried_again()
    {
        using var installer = UpdateService.UseInstallerForTests(_ => throw new Win32Exception(1260, "Durch eine Richtlinie blockiert."));
        var window = await TestData.WindowAsync();
        window.ShowSettings(SettingsPage.UpdatesTab);
        await UpdateCoordinator.CheckAsync();
        await TestData.SettleAsync();
        var page = window.SettingsPage;
        Assert.Equal("Version 0.1.7 ist verfügbar.", page.UpdateMessage.Text);
        Assert.True(page.InstallUpdateButton.IsVisible);

        WindowTests.Click(page.InstallUpdateButton);
        Assert.False(page.InstallUpdateButton.IsEnabled);
        for (var round = 0; round < 50 && page.UpdateProgress.IsVisible; round++)
        {
            await TestData.SettleAsync(2);
        }

        await TestData.SettleAsync(); // the build that was tried is stored: the page loads again and keeps the message
        Assert.False(page.UpdateProgress.IsVisible);
        Assert.True(page.InstallUpdateButton.IsEnabled);
        Assert.Equal(UpdateService.CanUpdate, page.CheckUpdateButton.IsEnabled);
        Assert.Equal("Das Update ist fehlgeschlagen: Durch eine Richtlinie blockiert.", page.UpdateMessage.Text);
        TestData.Keep(window, "update-refused");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Where_MatBiz_cannot_replace_itself_the_page_leads_to_GitHub()
    {
        using var installer = UpdateService.UseInstallerForTests(_ => { }, canReplaceProgram: false);
        var window = await TestData.WindowAsync();
        window.ShowSettings(SettingsPage.UpdatesTab);
        await UpdateCoordinator.CheckAsync();
        await TestData.SettleAsync();
        Assert.Equal("Version 0.1.7 ist da: Lade sie von GitHub und zieh MatBiz in „Programme“.", window.SettingsPage.UpdateMessage.Text);
        Assert.False(window.SettingsPage.InstallUpdateButton.IsVisible);
        TestData.Keep(window, "update-by-hand");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task While_an_update_starts_no_second_check_and_no_second_try_can_begin()
    {
        var window = await TestData.WindowAsync();
        window.ShowSettings(SettingsPage.UpdatesTab);
        await UpdateCoordinator.CheckAsync();
        await TestData.SettleAsync();
        var page = window.SettingsPage;
        var enabled = new List<(bool Check, bool Install)>();
        _channel.OnPackage = async () =>
        {
            // in the middle of the installation the page loads again, as when the build that is tried is stored or a check in the background ends
            SettingsService.Remember(settings => settings with { AttemptedUpdateBuild = 3 });
            await UpdateCoordinator.CheckAsync();
            await TestData.SettleAsync();
            enabled.Add((page.CheckUpdateButton.IsEnabled, page.InstallUpdateButton.IsEnabled));
        };
        using var installer = UpdateService.UseInstallerForTests(_ => throw new Win32Exception(1260, "Durch eine Richtlinie blockiert."));
        WindowTests.Click(page.InstallUpdateButton);
        await TestData.UntilAsync(() => page.UpdateMessage.Text?.StartsWith("Das Update ist fehlgeschlagen", StringComparison.Ordinal) == true && !page.UpdateProgress.IsVisible);
        Assert.Equal([(false, false)], enabled);
        Assert.Equal((UpdateService.CanUpdate, true), (page.CheckUpdateButton.IsEnabled, page.InstallUpdateButton.IsEnabled)); // it can be tried again
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task What_is_said_about_an_update_never_promises_an_installation_MatBiz_cannot_do()
    {
        SettingsService.Update(settings => settings with { InstallUpdatesAutomatically = false });
        using (UpdateService.UseInstallerForTests(_ => { }))
        {
            Assert.Equal("MatBiz 0.1.7 kann installiert werden (Einstellungen › Updates).", UpdateCoordinator.Announcement(await UpdateCoordinator.CheckAsync()));
        }

        using var installer = UpdateService.UseInstallerForTests(_ => { }, canReplaceProgram: false);
        const string way = "Version 0.1.7 ist da: Lade sie von GitHub und zieh MatBiz in „Programme“.";
        Assert.Equal(way, UpdateCoordinator.Announcement(await UpdateCoordinator.CheckAsync()));
        var window = await TestData.WindowAsync();
        window.ShowAbout();
        await TestData.SettleAsync();
        var about = (AboutPage)window.CurrentPage!;
        Assert.Equal((way, "Zu den Updates …"), (about.UpdateText.Text, about.UpdateLabel.Text));
        Assert.Null(UpdateCoordinator.Announcement(new UpdateCheckResult(false, "")));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_update_in_the_background_waits_for_the_display()
    {
        var (interval, settling) = (MatDesktop.MatDisplay.Interval, MatDesktop.MatDisplay.Settling);
        var (isOn, exits) = (false, 0);
        var started = new List<string>();
        using var installer = UpdateService.UseInstallerForTests(started.Add);
        (MatDesktop.MatDisplay.Probe, MatDesktop.MatDisplay.Interval, MatDesktop.MatDisplay.Settling) = (() => isOn, TimeSpan.FromMilliseconds(1), TimeSpan.Zero);
        UpdateCoordinator.Exit = () => exits++;
        try
        {
            await UpdateCoordinator.CheckInBackgroundAsync();
            await TestData.SettleAsync();
            Assert.Empty(_channel.Requests);

            isOn = true;
            await TestData.UntilAsync(() => exits == 1);
            Assert.Single(started);
        }
        finally
        {
            isOn = true;
            UpdateCoordinator.Exit = UpdateCoordinator.EndProgram;
            (MatDesktop.MatDisplay.Interval, MatDesktop.MatDisplay.Settling) = (interval, settling);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)] // MatBiz.app lies where this person may not write
    [InlineData(true)] // the installation of this build failed before
    public async Task The_check_in_the_background_does_not_start_over_what_cannot_work(bool canReplaceProgram)
    {
        var started = new List<string>();
        using var installer = UpdateService.UseInstallerForTests(started.Add, canReplaceProgram);
        SettingsService.Remember(settings => settings with { AttemptedUpdateBuild = canReplaceProgram ? NewBuild : 0 });
        Assert.True(SettingsService.Get().InstallUpdatesAutomatically);

        await UpdateCoordinator.CheckInBackgroundAsync();

        Assert.True(UpdateService.LastResult!.IsUpdateAvailable);
        Assert.False(UpdateCoordinator.InstallsWithoutAsking(UpdateService.LastResult.Manifest!));
        Assert.Empty(started);
        Assert.EndsWith(UpdateService.ManifestFileName, Assert.Single(_channel.Requests)); // no package was downloaded for nothing
    }

    /// <summary>The release of a channel with one build: its manifest and its package.</summary>
    internal sealed class Channel : HttpMessageHandler
    {
        private static readonly byte[] Package = "package"u8.ToArray();

        public List<string> Requests { get; } = [];

        /// <summary>What happens while the package is downloaded.</summary>
        public Func<Task>? OnPackage { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            lock (Requests)
            {
                Requests.Add(url);
            }

            var isManifest = url.EndsWith(UpdateService.ManifestFileName, StringComparison.Ordinal);
            if (!isManifest && OnPackage is { } onPackage)
            {
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(onPackage);
            }

            var hash = Convert.ToHexStringLower(SHA256.HashData(Package));
            var manifest = new UpdateManifest("0.1.7", "release", NewBuild, "Setup.exe", hash, DateTimeOffset.UnixEpoch,
                new Dictionary<string, UpdatePackage> { [UpdateService.PlatformKey] = new("Setup.exe", hash) });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = isManifest
                    ? new StringContent(System.Text.Json.JsonSerializer.Serialize(manifest), Encoding.UTF8, "application/json")
                    : new ByteArrayContent(Package),
            };
        }
    }
}
