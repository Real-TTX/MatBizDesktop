using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Tests;

/// <summary>
/// The rolling release of a channel puts every build under the same address: an update whose manifest an earlier check read downloads the
/// build of now instead of failing with "Prüfsumme stimmt nicht" until the next check. Only a package with the right checksum is started, and an installation that
/// fails does not start over by itself. Nothing here is really started (<see cref="UpdateService.UseInstallerForTests"/>).
/// </summary>
public sealed class UpdateChannelTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task An_update_found_hours_ago_downloads_the_build_the_channel_holds_now()
    {
        var channel = new Channel(Manifest(7, "0.1.7"));
        using var _ = UpdateService.UseHttpHandlerForTests(channel);

        var fresh = await UpdateService.FreshManifestAsync(Manifest(5, "0.1.5"), CancellationToken.None);

        Assert.Equal(7, fresh.BuildNumber);
        Assert.Equal("0.1.7", fresh.Version);
        Assert.EndsWith("/release-channel/" + UpdateService.ManifestFileName, Assert.Single(channel.Requests));
    }

    [Fact]
    public async Task The_same_build_another_channel_or_an_unreadable_manifest_keep_the_update_that_was_found()
    {
        var found = Manifest(7, "0.1.7");

        using (UpdateService.UseHttpHandlerForTests(new Channel(Manifest(7, "0.1.7"))))
        {
            Assert.Same(found, await UpdateService.FreshManifestAsync(found, CancellationToken.None));
            Assert.Null(await UpdateService.NewerManifestAsync(found, CancellationToken.None)); // a damaged download stays damaged
        }

        using (UpdateService.UseHttpHandlerForTests(new Channel(Manifest(9, "0.1.9", channel: "nightly"))))
        {
            Assert.Same(found, await UpdateService.FreshManifestAsync(found, CancellationToken.None));
        }

        using (UpdateService.UseHttpHandlerForTests(new Channel(null)))
        {
            Assert.Same(found, await UpdateService.FreshManifestAsync(found, CancellationToken.None));
        }
    }

    [Fact]
    public async Task A_package_with_the_right_checksum_is_started()
    {
        var channel = new Channel(Manifest(7, "0.1.7"));
        using var http = UpdateService.UseHttpHandlerForTests(channel);
        var started = new List<string>();
        using var installer = UpdateService.UseInstallerForTests(started.Add);

        await UpdateService.DownloadAndStartInstallerAsync(Manifest(7, "0.1.7"));

        var package = Assert.Single(started);
        Assert.Equal(Path.Combine(AppPaths.UpdateDirectory, PackageOf(7)), package);
        Assert.Equal(Content(7), File.ReadAllBytes(package));
    }

    [Fact]
    public async Task A_package_with_a_wrong_checksum_starts_nothing_and_is_deleted()
    {
        var channel = new Channel(Manifest(7, "0.1.7")) { Damaged = [7] };
        using var http = UpdateService.UseHttpHandlerForTests(channel);
        var started = new List<string>();
        using var installer = UpdateService.UseInstallerForTests(started.Add);

        var refused = await Assert.ThrowsAsync<BusinessException>(() => UpdateService.DownloadAndStartInstallerAsync(Manifest(7, "0.1.7")));

        Assert.Contains("Prüfsumme", refused.Message);
        Assert.Empty(started);
        Assert.False(File.Exists(Path.Combine(AppPaths.UpdateDirectory, PackageOf(7))));
        Assert.Equal(0, SettingsService.Get().AttemptedUpdateBuild);
    }

    [Fact]
    public async Task A_build_replaced_since_the_check_or_during_the_download_is_fetched_anew()
    {
        var started = new List<string>();
        using var installer = UpdateService.UseInstallerForTests(started.Add);

        var replacedBefore = new Channel(Manifest(7, "0.1.7"));
        using (UpdateService.UseHttpHandlerForTests(replacedBefore))
        {
            await UpdateService.DownloadAndStartInstallerAsync(Manifest(5, "0.1.5"));
        }

        Assert.DoesNotContain(replacedBefore.Requests, request => request.EndsWith(PackageOf(5), StringComparison.Ordinal));

        var replacedMeanwhile = new Channel(Manifest(8, "0.1.8")) { Damaged = [8], AfterPackage = Manifest(9, "0.1.9") };
        using (UpdateService.UseHttpHandlerForTests(replacedMeanwhile))
        {
            await UpdateService.DownloadAndStartInstallerAsync(Manifest(8, "0.1.8"));
        }

        Assert.Equal([PackageOf(7), PackageOf(9)], started.Select(Path.GetFileName));
        Assert.Equal(9, SettingsService.Get().AttemptedUpdateBuild);
    }

    [Fact]
    public async Task A_build_whose_installation_failed_is_never_installed_automatically_again()
    {
        AppInfo.Pin("0.1.5", "release", buildNumber: 5);
        using var installer = UpdateService.UseInstallerForTests(_ => { });
        using (UpdateService.UseHttpHandlerForTests(new Channel(Manifest(7, "0.1.7"))))
        {
            var found = await UpdateService.CheckAsync();
            Assert.Equal((true, true, "Version 0.1.7 ist verfügbar."), (found.IsUpdateAvailable, found.CanInstall, found.Message));
            Assert.True(UpdateService.MayInstallAutomatically(found.Manifest!));
            await UpdateService.DownloadAndStartInstallerAsync(found.Manifest!);

            // the installation failed and the old build started again: it read its settings anew and finds the same update
            SettingsStore.Reset();
            var again = await UpdateService.CheckAsync();
            Assert.False(UpdateService.MayInstallAutomatically(again.Manifest!));
            Assert.Equal((true, true), (again.IsUpdateAvailable, again.CanInstall)); // by hand it may be tried again
            Assert.Contains("ließ sich nicht installieren", again.Message);
        }

        using (UpdateService.UseHttpHandlerForTests(new Channel(Manifest(8, "0.1.8"))))
        {
            Assert.True(UpdateService.MayInstallAutomatically((await UpdateService.CheckAsync()).Manifest!)); // the next build gets its own try
        }
    }

    [Fact]
    public async Task Where_MatBiz_cannot_replace_itself_it_downloads_nothing_and_names_the_way()
    {
        AppInfo.Pin("0.1.5", "release", buildNumber: 5);
        var channel = new Channel(Manifest(7, "0.1.7"));
        using var http = UpdateService.UseHttpHandlerForTests(channel);
        var started = new List<string>();
        using var installer = UpdateService.UseInstallerForTests(started.Add, canReplaceProgram: false);

        var found = await UpdateService.CheckAsync();
        Assert.Equal((true, false), (found.IsUpdateAvailable, found.CanInstall));
        Assert.Contains("Lade sie von GitHub", found.Message);
        Assert.False(UpdateService.MayInstallAutomatically(found.Manifest!));
        await Assert.ThrowsAsync<BusinessException>(() => UpdateService.DownloadAndStartInstallerAsync(found.Manifest!));

        Assert.Empty(started);
        Assert.All(channel.Requests, request => Assert.EndsWith(UpdateService.ManifestFileName, request));
    }

    [Fact]
    public async Task Whatever_stops_an_update_is_said_in_words_and_stands_in_the_log()
    {
        // Windows refuses the program (Defender, a policy), the folder is closed: not only what the network throws
        foreach (var problem in new Exception[] { new Win32Exception(1260, "blocked by policy"), new UnauthorizedAccessException("no access"), new IOException("disk full") })
        {
            using var http = UpdateService.UseHttpHandlerForTests(new Channel(Manifest(7, "0.1.7")));
            using var installer = UpdateService.UseInstallerForTests(_ => throw problem);
            var refused = await Assert.ThrowsAsync<BusinessException>(() => UpdateService.DownloadAndStartInstallerAsync(Manifest(7, "0.1.7")));
            Assert.Equal(problem.Message, refused.Message);
        }

        // the tests are no .app: without the switch macOS would stop at the question whether MatBiz may replace itself
        using (UpdateService.UseInstallerForTests(_ => Assert.Fail("Nothing was downloaded, so nothing may start.")))
        using (UpdateService.UseHttpHandlerForTests(new Channel(Manifest(7, "0.1.7")) { TimesOut = true }))
        {
            var refused = await Assert.ThrowsAsync<BusinessException>(() => UpdateService.DownloadAndStartInstallerAsync(Manifest(7, "0.1.7")));
            Assert.Equal("GitHub antwortet nicht.", refused.Message);
        }

        var log = File.ReadAllText(Assert.Single(Directory.GetFiles(AppPaths.LogDirectory, "matbiz-*.log")));
        Assert.Equal(4, log.Split("ERROR Update to 0.1.7 failed").Length - 1);
        Assert.Contains("blocked by policy", log);
    }

    private static byte[] Content(int buildNumber) => Encoding.UTF8.GetBytes($"package of build {buildNumber}");

    /// <summary>The file this system downloads of a build.</summary>
    private static string PackageOf(int buildNumber) => UpdateService.PackageFor(Manifest(buildNumber, "0"), UpdateService.PlatformKey)!.File;

    private static UpdateManifest Manifest(int buildNumber, string version, string channel = "release")
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Content(buildNumber)));
        var win = new { file = $"Setup-{buildNumber}.exe", sha256 = hash };
        var zip = new { file = $"App-{buildNumber}.zip", sha256 = hash };
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            version,
            channel,
            buildNumber,
            setup = win.file,
            sha256 = win.sha256,
            publishedAt = "2026-12-12T10:00:00Z",
            packages = new Dictionary<string, object>
            {
                ["win-x64"] = win, ["win-arm64"] = win, ["osx-arm64"] = zip, ["osx-x64"] = zip, ["linux-x64"] = zip, ["linux-arm64"] = zip,
            },
        });
        return System.Text.Json.JsonSerializer.Deserialize<UpdateManifest>(json)!;
    }

    /// <summary>The release of a channel: answers its manifest (500 when there is none) and the packages of every build.</summary>
    private sealed class Channel(UpdateManifest? manifest) : HttpMessageHandler
    {
        private UpdateManifest? _manifest = manifest;

        public List<string> Requests { get; } = [];

        /// <summary>The builds whose package is not what the manifest says.</summary>
        public int[] Damaged { get; init; } = [];

        /// <summary>The build the channel gets while a package is downloaded.</summary>
        public UpdateManifest? AfterPackage { get; init; }

        /// <summary>The packages never come.</summary>
        public bool TimesOut { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request.RequestUri!.ToString());
            }

            var file = Path.GetFileName(request.RequestUri!.AbsolutePath);
            if (file != UpdateService.ManifestFileName)
            {
                if (TimesOut)
                {
                    throw new TaskCanceledException("HttpClient.Timeout");
                }

                var build = int.Parse(new string(file.Where(char.IsAsciiDigit).ToArray()));
                _manifest = AfterPackage ?? _manifest;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Damaged.Contains(build) ? [1, 2, 3] : Content(build)) });
            }

            return Task.FromResult(_manifest is null
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(_manifest), Encoding.UTF8, "application/json"),
                });
        }
    }
}
