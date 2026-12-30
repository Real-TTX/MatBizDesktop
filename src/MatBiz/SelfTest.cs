using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Devices;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz;

/// <summary>
/// "MatBiz.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could break silently: the JSON of
/// the settings and the update manifest, SQLite, the DTOs of MatBiz.Contracts, the install options, the protected token store, Windows shortcuts (COM) and every
/// window with its bindings. It runs in a fresh temporary data folder (Program sets it), never touches the user's data, writes a report and ends with exit code 0
/// (all passed) or 1. CI runs it on every Windows build. "--headless" behind it runs the same checks without a window on the screen.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";
    public const string HeadlessArgument = "--headless";

    public static async Task<int> RunAsync(string reportPath)
    {
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
        var report = new StringBuilder($"MatBiz {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark, CheckForUpdates = false });
            SettingsStore.Reset();
            Ensure(SettingsService.Get() is { Theme: ThemeChoice.Dark, CheckForUpdates: false }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", async () =>
        {
            const string json = """{"version":"0.1.9-20261214","channel":"release","buildNumber":9,"setup":"MatBizSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"MatBizSetup.exe","sha256":"AB"}}}""";
            var manifest = await new StringContent(json, Encoding.UTF8, "application/json").ReadFromJsonAsync<UpdateManifest>();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "MatBizSetup.exe", "manifest not read");
            return "";
        });

        await Check("database (SQLite)", () => Task.FromResult($"SQLite {Database.Open()}"));

        await Check("MatBiz.Contracts (DTO, JSON)", () =>
        {
            var sent = SampleCompany.Me();
            var json = JsonSerializer.Serialize(sent, MatBizJson.Default.MeDto);
            var back = JsonSerializer.Deserialize(json, MatBizJson.Default.MeDto);
            Ensure(back is not null && JsonSerializer.Serialize(back, MatBizJson.Default.MeDto) == json && json.Contains("Klangwerk HiFi GmbH", StringComparison.Ordinal), "MeDto did not come back as it was sent");
            return Task.FromResult($"{json.Length} characters");
        });

        await Check("documents (DTO, JSON, sums)", () =>
        {
            CacheKinds.Reset();
            ModulePages.RegisterKinds();
            foreach (var (document, _, _) in SampleCompany.Documents())
            {
                var json = JsonSerializer.Serialize(document, DocumentJson.Default.DocumentDto);
                var back = JsonSerializer.Deserialize(json, DocumentJson.Default.DocumentDto)!;
                Ensure(JsonSerializer.Serialize(back, DocumentJson.Default.DocumentDto) == json, $"{document.Number} did not come back as it was sent");
                var input = JsonSerializer.Deserialize(JsonSerializer.Serialize(DocumentService.InputOf(back), DocumentJson.Default.DocumentInput), DocumentJson.Default.DocumentInput)!;
                Ensure(DocumentService.TotalsOf(input, back.TypeId).Totals.Payable == document.Totals.Payable, $"{document.Number} has other sums here");
            }

            return Task.FromResult($"{SampleCompany.Documents().Count} documents");
        });

        await Check("stock, purchases, delivery notes (DTO, JSON)", () =>
        {
            var stock = new SampleStock();
            Same(stock.Stocktakes[SampleStock.OpenStocktake], StockJson.Default.StocktakeDto);
            Same(stock.Movements[^1], StockJson.Default.MovementDto);
            Same(stock.Receipts[0], PurchasingJson.Default.ReceiptDto);
            Same(stock.Proposal(), PurchasingJson.Default.ReorderProposalDto);
            Same(stock.Deliveries[SampleStock.DraftDelivery], DocumentJson.Default.DeliveryDto);
            foreach (var (order, _, _) in SampleStock.PurchaseOrders())
            {
                Same(order, DocumentJson.Default.DocumentDto);
            }

            return Task.FromResult($"{stock.Movements.Count} movements");
        });

        await Check("printing (no job is sent)", () => Task.FromResult(Platform.Printing.Probe(SamplePaper.Draw(SampleCompany.Documents()[0].Document, 72))));

        await Check("printers and trays (only asked)", () => Task.FromResult(Platform.Printing.Names() is { Count: > 0 } names
            ? string.Join("; ", names.Select(name => $"{name} ({Platform.Printing.SourcesOf(name).Count} trays)")) : "none"));

        await Check("labels", async () =>
        {
            Session.OpenSample();
            var item = SampleCompany.Items()[0];
            var sizes = new List<string>();
            foreach (var format in LabelFormats.All)
            {
                using var picture = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(await Platform.LabelService.RenderAsync(item, format)));
                Ensure(picture.PixelSize.Width == (int)Math.Round(format.Width / 25.4 * 300), $"{format.Key} is {picture.PixelSize}");
                sizes.Add($"{format.Key} {picture.PixelSize.Width}x{picture.PixelSize.Height}");
            }

            Session.CloseSample();
            return string.Join(", ", sizes);
        });

        await Check("scanner (times of the keys)", () =>
        {
            string? code = null;
            var typed = "";
            var detector = new ScanDetector(TimeSpan.FromMilliseconds(30), 6);
            detector.Scanned += scan => code = scan;
            detector.Typed += text => typed += text;
            for (var (at, keys) = (0, "4006381333931\r"); at < keys.Length; at++)
            {
                detector.Feed(keys[at], TimeSpan.FromMilliseconds(1000 + (at * 5)));
            }

            Ensure(code == "4006381333931" && typed.Length == 0, "a scan was not recognised");
            var now = Platform.KeyClock.Now;
            Ensure(Platform.KeyClock.Now >= now, "the clock of the keys goes back");
            return Task.FromResult("");
        });

        await Check("menu, home, search (JSON)", () =>
        {
            Same(SampleCompany.Menu(), ShellJson.Default.MenuDto);
            Same(SampleCompany.Home(), ShellJson.Default.HomeDto);
            Same(SampleCompany.Search("nord"), ShellJson.Default.SearchResultDto);
            Same(SampleCompany.Close(SampleCompany.Home().Todos[0].Id)!, ShellJson.Default.TodoDto);
            return Task.FromResult("");
        });

        await Check("MatBiz client API (JSON, sign-in in the browser)", async () =>
        {
            DeviceKeys.UseStoreForTests(MatTokenStore.InMemory());
            ServerHttp.UseHandlerForTests(new SampleServer(), (_, _) => Task.CompletedTask);
            try
            {
                string? page = null;
                var connection = await ConnectionService.ConnectAsync(SampleCompany.ServerUrl, url => page = url);
                Ensure(page == SampleServer.Page && connection is { AccountName: "anna@klangwerk.example", IsOpen: true }, "not signed in");
                Ensure(Session.Company?.Name == SampleCompany.Name && Session.HasModule("contacts"), "me not read");
                await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
                Ensure(Session.Company?.Name == SampleCompany.OtherName, "the company did not change");
                Ensure(await ConnectionService.DisconnectAsync(connection!.Id) && Session.Me is null && ConnectionService.List().Count == 0, "not disconnected");
                return "";
            }
            finally
            {
                ServerHttp.UseHandlerForTests(null);
                DeviceKeys.UseStoreForTests(null);
            }
        });

        await Check("MatCloud contract (copy, JSON)", async () =>
        {
            CloudKeys.UseStoreForTests(MatTokenStore.InMemory());
            CloudClient.UseHandlerForTests(new SampleCloud(), (_, _) => Task.CompletedTask);
            try
            {
                string? page = null;
                var account = await CloudService.ConnectInBrowserAsync(CloudService.DefaultServer, url => page = url);
                Ensure(page == SampleCloud.Page && account is { UserName: "anna@klangwerk.example" }, "not signed in");
                account = await CloudService.CheckAsync();
                Ensure(account is { State: CloudState.Connected, DisplayName: "Anna Beispiel" }, "the account was not read");
                Ensure(ServerDirectory.ListOffered() is [{ ServerUrl: "https://biz.alpenklang.example", CompanyName: SampleCompany.OtherName }], "the servers were not read");
                Ensure(await CloudService.DisconnectAsync() && CloudService.Account is null && ServerDirectory.ListOffered().Count == 0, "not signed out");
                return "";
            }
            finally
            {
                await ServerDirectory.SettledAsync();
                CloudClient.UseHandlerForTests(null);
                CloudKeys.UseStoreForTests(null);
            }
        });

        await Check("drafts that wait (SQLite, JSON)", () =>
        {
            var owner = new CacheOwner(Guid.NewGuid(), SampleCompany.Id, Guid.NewGuid(), SampleCompany.ServerUrl);
            var drafts = SampleCompany.WaitingDrafts();
            OutboxStore.Change(owner, _ => (drafts, true));
            Outbox.Reset(); // out of the file, not out of the memory
            var read = OutboxStore.Read(owner).Entries;
            Ensure(read.SequenceEqual(drafts), "the drafts did not survive");
            Ensure(read.All(entry => Outbox.DocumentOf(entry) is { Lines.Count: > 0, Totals.Gross: > 0 }) && Outbox.ServerDocumentOf(read[0]) is not null, "a draft cannot be read");
            OutboxStore.DeleteAll(owner.ConnectionId);
            Ensure(!Directory.Exists(OutboxStore.FolderOf(owner.ConnectionId)), "the drafts were not deleted");
            return Task.FromResult($"{read.Count} drafts");
        });

        await Check("cache (SQLite, sync, a change)", async () =>
        {
            var server = new SampleServer();
            DeviceKeys.UseStoreForTests(MatTokenStore.InMemory());
            ServerHttp.UseHandlerForTests(server, (_, _) => Task.CompletedTask);
            CacheKinds.Reset();
            ModulePages.RegisterKinds();
            SyncService.Start();
            try
            {
                var connection = await ConnectionService.ConnectAsync(SampleCompany.ServerUrl, _ => { });
                Ensure(await SyncService.SyncNowAsync() && ContactService.Find(SampleCompany.Id) is { Name: SampleCompany.Name }, "the record did not arrive");
                var made = await ContactService.SaveAsync(null, ContactService.New(ContactKind.Company) with { Name = "Neu" }, 0, new WriteAttempt());
                Ensure(Cache.Count<ContactDto>() == 2 && Cache.Search("neu").Single().Id == made.Id, "the change is not in the cache");

                // the next start, without the server: what is there comes out of the file
                await SyncService.StopAsync();
                server.IsReachable = false;
                SyncService.Start();
                Ensure(!await SyncService.SyncNowAsync() && SyncService.Status.State == SyncState.Offline && Cache.Count<ContactDto>() == 2, "the cache was not read again");
                var size = await SyncService.SizeAsync();
                Ensure(size > 0, "no cache file");
                server.IsReachable = true;
                Ensure(await ConnectionService.DisconnectAsync(connection!.Id) && !Directory.Exists(CacheStore.FolderOf(connection.Id)), "the cache was not deleted");
                return $"{size} bytes";
            }
            finally
            {
                await SyncService.StopAsync();
                CacheKinds.Reset();
                ServerHttp.UseHandlerForTests(null);
                DeviceKeys.UseStoreForTests(null);
            }
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null, MinimizeToTray: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            var id = Guid.NewGuid();
            var stored = DeviceKeys.Save(id, "geheim");
            try
            {
                Ensure(DeviceKeys.Read(id, stored) == "geheim", "token not read back");
            }
            finally
            {
                DeviceKeys.Delete(id);
            }

            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "MatBiz.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Self test", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            ModulePages.RegisterKinds(); // as the start of the program does
            ModulePages.Register();
            var window = new MainWindow();
            window.ShowFromTray();
            await Settle(20);
            Ensure(window.CurrentPage is Pages.TodayPage, "Heute is not the first page");
            foreach (var tab in new[] { Pages.SettingsPage.GeneralTab, Pages.SettingsPage.PrintingTab, Pages.SettingsPage.UpdatesTab, Pages.SettingsPage.AdvancedTab })
            {
                window.ShowSettings(tab);
                await Settle();
            }

            window.ShowAbout();
            await Settle();
            CloudService.ShowSample(SampleCompany.Cloud, SampleCompany.OfferedServers);
            window.ShowConnections();
            await Settle();
            Ensure(window.CurrentPage is Pages.ConnectionsPage { Cloud.SignInButtons.Count: 2 }, "the servers from MatCloud are not offered");
            window.ShowCloud();
            await Settle();
            CloudService.ShowSample(null);
            Session.OpenSample();
            await Settle();
            Ensure(window.CompanySwitch.Text == SampleCompany.Name, "the title bar does not name the company");
            SyncService.ShowSample(new SyncStatus(SyncState.Online, SampleCompany.Connection.Host, AppClock.UtcNow, CanWrite: true));
            await Settle();
            Ensure(window.SyncState.Text.Contains(SampleCompany.Connection.Host, StringComparison.Ordinal), "the foot of the menu does not name the server");
            SyncService.ShowSample(new SyncStatus(SyncState.None));
            window.ShowConnection(SampleCompany.Connection.Id);
            await Settle();
            window.ShowToday();
            await Settle(20);
            Ensure(window.Menu.Entries.Count == 17 && window.Menu.Find("invoicing.Menu.Invoices") is { Badge: > 0 }, "the menu does not have the modules of the company");
            Ensure(window.CurrentPage is Pages.TodayPage { Title: "Guten Morgen, Anna" or "Guten Tag, Anna" or "Guten Abend, Anna", Rows: 5 }, "Heute does not show what needs doing");
            window.ShowSearch();
            ((Pages.SearchPage)window.CurrentPage!).Field.Text = "nord";
            await Settle(20);
            Ensure(((Pages.SearchPage)window.CurrentPage!).Rows.Count > 0, "the search found nothing");
            window.Show(Pages.ContactPages.Key);
            await Settle(20);
            Ensure(window.CurrentPage is Pages.ContactsPage { List.Matching.Count: 7 }, "the customers are not in their list");
            window.OpenRecord(ContactService.Type, SampleCompany.IdOf(SampleCompany.Hafenblick));
            await Settle(20);
            Ensure(window.CurrentPage is Pages.ContactForm { NameBox.Text: "Hotel Hafenblick KG" }, "the contact is not in its form");
            window.Show(Pages.ItemPages.Key);
            await Settle(20);
            Ensure(window.CurrentPage is Pages.ItemsPage { List.Matching.Count: > 0 }, "the items are not in their list");
            window.OpenRecord(ItemService.Type, SampleCompany.IdOf(SampleCompany.Turntable));
            (window.CurrentPage as Pages.ItemForm)?.Tabs.SelectedIndex = 1; // the prices are asked for when they are seen
            await Settle(20);
            Ensure(window.CurrentPage is Pages.ItemForm { Prices.Items.Count: 3 }, "the item does not have its prices");
            window.Show(DocumentKinds.InvoicesKey);
            await Settle(20);
            Ensure(window.CurrentPage is Pages.DocumentListPage { List.Matching.Count: > 5 }, "the invoices are not in their list");
            window.OpenRecord(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.OpenOrder));
            await Settle(20);
            Ensure(window.CurrentPage is Pages.DocumentForm { Lines.Table.ItemCount: 4 }, "the order does not have its lines");
            window.ShowToday();
            window.Sides.OpenRecord(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.OpenOrder));
            window.Sides.OpenRecord(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.OpenOrder));
            await Settle(20);
            Ensure(window.Sides.Open is [{ CurrentPage: Pages.DocumentForm { Lines.Table.ItemCount: 4 } }], "the order does not open in a window of its own");
            window.Sides.CloseAll();
            window.Show(ReportService.MenuKey);
            await Settle(20);
            Ensure(window.CurrentPage is Pages.ReportsPage { Chart: { CanDraw: true, Rows.Count: > 27 }, ViewButtons.Count: 3 }, "the reports do not show the revenue");
            Session.CloseSample();
            if (OperatingSystem.IsWindows())
            {
                foreach (var isUninstall in new[] { false, true })
                {
                    var setup = Setup.MatBizSetup.Create(isUninstall, isUpdate: false, installedVersion: null, InstallService.ProgramFolder, _ => Task.CompletedTask);
                    setup.Show();
                    await Settle();
                    setup.Close();
                }
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            var problem = Dialogs.ProblemReportDialog.ShowUnseen();
            Ensure(problem is not null, "the problem report was not shown");
            await Settle();
            problem!.Close();

            var question = Dialogs.ConfirmDialog.AskAsync(window, "Self test", "Self test", "OK");
            await Settle();
            Dialogs.ConfirmDialog.Current!.Answer(true);
            Ensure(await question, "the question was not answered");

            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        Database.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>What is sent comes back as it was, also in the trimmed program.</summary>
    private static void Same<T>(T sent, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        var json = JsonSerializer.Serialize(sent, type);
        Ensure(json.Length > 100 && JsonSerializer.Serialize(JsonSerializer.Deserialize(json, type)!, type) == json, $"{typeof(T).Name} did not come back as it was sent");
    }

    /// <summary>MatCloud for one sign-in, in the words of its contract (docs/CONTRACT.md there).</summary>
    private sealed class SampleCloud : HttpMessageHandler
    {
        public const string Page = CloudService.DefaultServer + "/Connect?code=KTRM-4827";

        private const string Account = """{"userName":"anna@klangwerk.example","displayName":"Anna Beispiel","deviceName":"ANNA-PC","app":"biz","serverVersion":"0.1.240","userId":7}""";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/devices/link" => $$"""{"code":"KTRM-4827","verificationUrl":"{{Page}}","pollToken":"poll","expiresInSeconds":600,"intervalSeconds":2}""",
                "/api/v1/devices/link/poll" => $$$"""{"state":"Approved","login":{"token":"self-test","deviceId":1,"account":{{{Account}}}}}""",
                "/api/v1/account" => Account,
                "/api/v1/sync/changes" => $$"""{"items":[{"collection":"servers","key":"{{SampleCompany.OtherId}}","data":"{\"serverUrl\":\"https://biz.alpenklang.example\",\"companyName\":\"{{SampleCompany.OtherName}}\"}","updatedAt":"2026-12-14T08:00:00+00:00","isDeleted":false,"source":"NOTEBOOK","revision":1}],"latest":1,"hasMore":false}""",
                "/api/v1/sync/push" => """{"results":[],"latest":1}""",
                _ => null,
            };
            return Task.FromResult(json is not null
                ? new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
        }
    }

    /// <summary>A server in memory that allows this computer at once, for the check of the client API.</summary>
    private sealed class SampleServer : HttpMessageHandler
    {
        public const string Page = SampleCompany.ServerUrl + "/Account/Devices/Link?code=WXYZ-1234";

        public bool IsReachable { get; set; } = true;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!IsReachable)
            {
                throw new HttpRequestException(HttpRequestError.ConnectionError, "The server of the self test is away.");
            }

            Guid? company = request.Headers.TryGetValues(ApiHeaders.Company, out var values) ? Guid.Parse(values.First()) : null;
            var json = (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("POST", "/api/apps/v1/device/start") => JsonSerializer.Serialize(new DeviceStartDto("code", "WXYZ-1234", Page, 5, 600), MatBizJson.Default.DeviceStartDto),
                ("POST", "/api/apps/v1/device/poll") => JsonSerializer.Serialize(new DeviceTokenDto("mbz_self_test", "Anna Beispiel"), MatBizJson.Default.DeviceTokenDto),
                ("GET", "/api/apps/v1/me") => JsonSerializer.Serialize(SampleCompany.Me(company), MatBizJson.Default.MeDto),
                ("GET", "/api/apps/v1/changes") => JsonSerializer.Serialize(Changes(request.RequestUri.Query.Length == 0), MatBizJson.Default.ChangesDto),
                ("POST", "/api/apps/v1/contacts") => WithRevision(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!).ToJsonString(),
                _ => null,
            };
            var isSignedOff = request.Method == HttpMethod.Delete && request.Headers.Authorization?.Parameter == "mbz_self_test";
            return json is not null
                ? new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(isSignedOff ? System.Net.HttpStatusCode.NoContent : System.Net.HttpStatusCode.NotFound);
        }

        /// <summary>One record at the first question, nothing after it.</summary>
        private static ChangesDto Changes(bool isFirst) => new("cursor", HasMore: false, Full: isFirst, isFirst
            ? [new ChangeEntryDto("contacts", ContactService.Type, SampleCompany.Id, 1, false, DateTimeOffset.UnixEpoch, JsonElement.Parse(WithRevision(JsonNode.Parse($$"""{"id":"{{SampleCompany.Id}}","name":"{{SampleCompany.Name}}"}""")!).ToJsonString()))]
            : []);

        private static JsonNode WithRevision(JsonNode record)
        {
            record["revision"] = 1;
            return record;
        }
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle(int rounds = 10)
    {
        for (var round = 0; round < rounds; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
