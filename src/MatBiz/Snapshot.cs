using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatDesktop;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Reports;
using MatBiz.Pages;
using MatBiz.Platform;

namespace MatBiz;

/// <summary>
/// "MatBiz --snapshot &lt;folder&gt;": draws the windows of MatBiz into PNG files without a screen (Avalonia headless with Skia, the
/// real windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the pictures of docs/images. It works in a
/// temporary data folder (Program sets it), with a pinned clock, version 0.1.0 on the nightly channel and a fixed computer name. The company in them is the sample one
/// (<see cref="SampleCompany"/>), without a server. No real drive, tray icon, registry value, key store, network or update check is touched.
/// </summary>
internal static class Snapshot
{
    public const string Argument = "--snapshot";

    /// <summary>"--language en" draws the pictures in English (German without it).</summary>
    public const string LanguageArgument = "--language";

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "0.1.0";

    public const string Channel = "nightly";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Monday, 14 December 2026, 09:47.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\MatBiz";

    private static readonly string DataFolder = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/MatBiz" : @"C:\Users\Anna\AppData\Local\MatBiz";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] SettingsTabs = [SettingsPage.GeneralTab, SettingsPage.PrintingTab, SettingsPage.InboxTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab];

    /// <summary>Every file a snapshot writes.</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        .. new[]
        {
            "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
            "main-start", "main-start-cloud", "connection-sign-in", "cloud-sign-in", "main-today", "main-rail", "main-two-modules", "main-without-home", "main-offline", "quotes-waiting", "quote-waiting", "outbox", "outbox-compare", "search", "search-nothing", "contacts", "contact-form", "items", "item-form", "quotes", "orders", "order-form", "order-head", "order-line", "order-parts", "invoices", "invoice-draft", "invoice-form", "invoice-preview", "stock", "stock-booking", "stocktake", "stocktake-count", "movements", "item-stock", "purchase-orders", "purchase-order", "receipt", "reorder", "order-stock", "delivery", "reports", "report-view", "side-window", "connections", "connections-cloud", "connection", "cloud", "labels", "label-57x32", "label-62x29", "label-100x50", "notice", "print-failed", "settings-general", "settings-printing", "settings-inbox", "settings-updates", "settings-advanced", "about",
        }.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
    ];

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: MatBiz {Argument} <folder>");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        // the pictures are German (docs/images) unless "--language en" asks for the English ones, whatever the language of the machine
        var at = Array.IndexOf(args, LanguageArgument);
        var language = at >= 0 && at + 1 < args.Length ? MatLanguage.Normalize(args[at + 1]) ?? MatLanguage.German : MatLanguage.German;
        Program.BuildHeadlessApp().SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        App.ApplyLanguage(language);

        int exitCode;
        try
        {
            var report = Render(folder);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        Database.Close();
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh
    /// one: the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        {
            // the setting Language is the one the pictures are drawn in (the row shows it chosen, without "Restart now")
            SettingsService.Update(settings => settings with { Language = MatLanguage.Setting });
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSetup(folder, theme, report);
                RenderMainWindow(folder, theme, report);
            }
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var file = $"setup-{page.ToString().ToLowerInvariant()}-{theme}.png";
            if (OperatingSystem.IsWindows())
            {
                RenderSetupPage(folder, file, page, report);
            }
            else
            {
                report.Skipped.Add((file, "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
            }
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, MatBizSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows the steps of an installation two thirds along (the running bar would show wherever its
    /// animation happens to be), Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        // An update brings 0.1.0 over 0.0.9; the uninstall removes the installed 0.1.0.
        var installed = page == SetupSnapshotPage.Update ? "0.0.9" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.MatBizSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            run.Progress.Report(new MatSetupReport(F("Installiere {0} nach {1}", "Installing {0} to {1}", AppInfo.DisplayName, ProgramFolder), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Programmdatei kopiert", "Program file copied"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Startmenü-Eintrag angelegt", "Start menu entry created"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Desktop-Verknüpfung angelegt", "Desktop shortcut created"), MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    private static void RenderMainWindow(string folder, string theme, SnapshotReport report)
    {
        var settings = SettingsService.Get();
        var window = new MainWindow();
        window.ShowFromTray();
        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;

        void Shot(string name, bool waitLonger = false)
        {
            Settle(window, waitLonger);
            for (var round = 0; window.IsLoading && round < 200; round++)
            {
                Settle(window); // an answer is on its way, or the search waits for the end of the typing
            }

            Settle(window);
            Save(window, folder, $"{name}-{theme}.png", report);
        }

        // the first start: no server yet, and the sign-in at one as it stands while the person is in the browser
        window.ShowToday();
        Shot("main-start", waitLonger: true);
        window.ShowConnection(null);
        ((ConnectionForm)window.CurrentPage!).ShowSample(SampleCompany.ServerUrl, new MatDeviceStart("", "WXYZ-1234", SampleCompany.ServerUrl, 5, 600));
        Shot("connection-sign-in");
        window.ShowCloud();
        ((CloudForm)window.CurrentPage!).ShowSample(new CloudCode("KTRM-4827", CloudService.DefaultServer));
        Shot("cloud-sign-in");
        CloudService.ShowSample(SampleCompany.Cloud, SampleCompany.OfferedServers[0]);
        window.ShowToday();
        Shot("main-start-cloud");
        CloudService.ShowSample(null);

        // connected, with a second server that removed this computer
        window.ShowToday();
        AppClock.Pin(new DateTimeOffset(Moment.Date.AddDays(-1).AddHours(17).AddMinutes(40), Moment.Offset));
        var removed = new Connection
        {
            Id = new Guid("0198c1a0-0000-7000-8000-0000000000c2"), ServerUrl = "https://biz.example.com", ServerName = "MatBiz", AccountName = "anna@example.com",
            State = ConnectionState.Lost, CheckedAt = AppClock.UtcNow,
        };
        AppClock.Pin(new DateTimeOffset(Moment.Date.AddHours(8).AddMinutes(2), Moment.Offset));
        Session.OpenSample();
        AppStore.Save(removed, "");
        AppClock.Pin(Moment);
        var online = new SyncStatus(SyncState.Online, SampleCompany.Connection.Host, Moment.AddSeconds(-12), CanWrite: true);
        SyncService.ShowSample(online);
        Shot("main-today");
        window.Menu.IsFolded = true;
        Shot("main-rail");
        window.Menu.IsFolded = false;
        SyncService.ShowSample(online with { State = SyncState.Offline, LastSync = Moment.AddMinutes(-6), CanWrite = false });
        Shot("main-offline");

        // drafts that wait for the server: in the list, in the form, on their own page and beside what the server has
        Outbox.ShowSample(SampleCompany.WaitingDrafts());
        window.Show(DocumentKinds.QuotesKey);
        ((DocumentListPage)window.CurrentPage!).List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(SampleCompany.WaitingQuote));
        Shot("quotes-waiting");
        window.OpenRecord(DocumentKinds.Quote, SampleCompany.IdOf(SampleCompany.WaitingQuote));
        Shot("quote-waiting");
        window.ShowOutbox();
        ((OutboxPage)window.CurrentPage!).Table.SelectedItem = Outbox.Find(SampleCompany.ConflictEntry);
        Shot("outbox");
        window.ShowOutbox(SampleCompany.ConflictEntry);
        Shot("outbox-compare");
        Outbox.ShowSample([]);
        SyncService.ShowSample(online);

        // the search: with records of several kinds, and with words nothing has
        window.ShowSearch();
        Settle(window);
        var search = (SearchPage)window.CurrentPage!;
        search.Field.Text = "nord";
        search.Field.CaretIndex = search.Field.Text.Length;
        Shot("search");
        search.Field.Text = "xylophon";
        Shot("search-nothing");
        search.Field.Text = "";

        // the pages of the modules, as they look to somebody with a mouse: the keyboard was in the search
        window.FocusManager?.ClearFocus();
        window.Show(ContactPages.Key);
        ((ContactsPage)window.CurrentPage!).List.Table.SelectedItem = ContactService.Find(SampleCompany.IdOf(SampleCompany.Hafenblick));
        Shot("contacts");
        window.OpenRecord(ContactService.Type, SampleCompany.IdOf(SampleCompany.Hafenblick));
        Shot("contact-form");
        window.Show(ItemPages.Key);
        ((ItemsPage)window.CurrentPage!).List.Table.SelectedItem = ItemService.Find(SampleCompany.IdOf(SampleCompany.Turntable));
        Shot("items");
        window.OpenRecord(ItemService.Type, SampleCompany.IdOf(SampleCompany.Turntable));
        ((ItemForm)window.CurrentPage!).Tabs.SelectedIndex = 1; // the prices say more than the names
        Shot("item-form");
        foreach (var (name, key, id) in new[] { ("quotes", DocumentKinds.QuotesKey, SampleCompany.SentQuote), ("orders", DocumentKinds.OrdersKey, SampleCompany.OpenOrder), ("invoices", DocumentKinds.InvoicesKey, SampleCompany.LatestInvoice) })
        {
            window.Show(key);
            ((DocumentListPage)window.CurrentPage!).List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(id));
            Shot(name);
        }

        window.OpenRecord(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.OpenOrder));
        Shot("order-form");
        ((DocumentForm)window.CurrentPage!).Tabs.SelectedIndex = 1;
        Shot("order-head");
        var order = DocumentService.Find(SampleCompany.IdOf(SampleCompany.OpenOrder), DocumentKinds.Order)!;
        window.Show(DocumentKinds.OrdersKey, new DocumentLineForm(order, order.Lines[0].Id, DocumentLineKind.Item));
        Shot("order-line");
        window.Show(DocumentKinds.OrdersKey, new DocumentPartsForm(DocumentService.Find(SampleCompany.IdOf(SampleCompany.ConfirmedOrder), DocumentKinds.Order)!, DocumentKinds.Invoice));
        Shot("order-parts");
        window.OpenRecord(DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.DraftInvoice));
        Shot("invoice-draft");
        window.OpenRecord(DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.LatestInvoice));
        Shot("invoice-form");
        ((DocumentForm)window.CurrentPage!).Tabs.SelectedIndex = 3;
        Shot("invoice-preview");

        // the stock, what is bought and what is sent
        window.Show(StockService.MenuKey);
        Shot("stock");
        window.Show(StockService.MenuKey, new StockBookingForm(true, SampleStock.Belt, SampleStock.MainStore));
        Shot("stock-booking");
        window.Show(StockService.MenuKey, new StocktakeForm(SampleStock.OpenStocktake));
        Shot("stocktake");
        window.Show(StockService.MenuKey, new StocktakeCountForm(SampleStock.OpenStocktake, SampleStock.Belt));
        Shot("stocktake-count");
        window.Show(StockService.MenuKey, new MovementsPage());
        Shot("movements");
        window.OpenRecord(ItemService.Type, SampleStock.Belt);
        var item = ((ItemForm)window.CurrentPage!).Tabs;
        item.SelectedIndex = item.Items.OfType<TabItem>().ToList().FindIndex(tab => tab.Header as string == T("Bestand", "Stock"));
        Shot("item-stock");
        window.Show(DocumentKinds.PurchasesKey);
        ((DocumentListPage)window.CurrentPage!).List.Table.SelectedItem = DocumentService.RowOf(SampleStock.PartlyReceivedOrder);
        Shot("purchase-orders");
        window.OpenRecord(DocumentKinds.PurchaseOrder, SampleStock.PartlyReceivedOrder);
        Shot("purchase-order");
        window.Show(DocumentKinds.PurchasesKey, new ReceiptForm(SampleStock.PartlyReceivedOrder));
        Shot("receipt");
        window.Show(DocumentKinds.PurchasesKey, new ReorderPage());
        Shot("reorder");
        window.OpenRecord(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.ConfirmedOrder));
        Shot("order-stock");
        window.OpenRecord(DocumentKinds.Delivery, SampleStock.DraftDelivery);
        Shot("delivery");
        window.Show(ReportService.MenuKey);
        Shot("reports");
        window.Show(ReportService.MenuKey, new ReportViewPage(ReportService.OverviewAsync(PeriodKind.Month).GetAwaiter().GetResult().Value!.Views![0]));
        Shot("report-view");
        window.ShowToday();

        // an order in a window of its own
        window.Sides.OpenRecord(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.OpenOrder));
        var side = window.Sides.Open[0];
        Settle(side, waitLonger: true);
        for (var round = 0; side.IsLoading && round < 200; round++)
        {
            Settle(side);
        }

        Settle(side);
        Save(side, folder, $"side-window-{theme}.png", report);
        window.Sides.CloseAll();

        // the labels, and what is said about a print that failed
        window.Show(ItemPages.Key, new LabelPage(ItemService.Find(SampleCompany.IdOf(SampleCompany.Turntable))));
        ((LabelPage)window.CurrentPage!).CountBox.Text = "4";
        ((LabelPage)window.CurrentPage!).TakeScan("A-00301");
        Shot("labels");
        foreach (var format in LabelFormats.All)
        {
            using var label = Controls.LabelView.Draw(LabelContent.Of(SampleCompany.Items()[0]), format, DocumentService.PrintDpi);
            label.Save(Path.Combine(folder, $"label-{format.Key}-{theme}.png"));
            report.Written.Add($"label-{format.Key}-{theme}.png");
        }

        window.OpenRecord(DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.LatestInvoice));
        PrintQueue.Enqueue(new PrintTask(T("Rechnung RE-2026-0431", "Invoice RE-2026-0431"), null, _ => throw new BusinessException(F("„{0}“ hat den Auftrag nicht angenommen.", "“{0}” did not take the job.", "Brother HL-L2350DW"))));
        PrintQueue.SettledAsync().GetAwaiter().GetResult();
        Shot("print-failed");
        foreach (var failure in PrintQueue.Failures)
        {
            PrintQueue.Drop(failure);
        }

        var notice = new MatNotification(T("Eingangsordner", "Incoming folder"), F("„{0}“ ist als Entwurf angekommen.", "“{0}” arrived as a draft.", "Rechnung-4711.pdf"), false, null);
        notice.Show();
        Settle(notice, waitLonger: true);
        Save(notice, folder, $"notice-{theme}.png", report);
        notice.Close();
        window.ShowToday();

        // a small company, and a server without "Heute"
        Session.OpenSample(["contacts", "invoicing"]);
        Shot("main-two-modules");
        Session.OpenSample(null, "home");
        Shot("main-without-home");
        Session.OpenSample();
        window.ShowConnections();
        Shot("connections");
        CloudService.ShowSample(SampleCompany.Cloud, SampleCompany.OfferedServers);
        Shot("connections-cloud");
        window.ShowCloud();
        Shot("cloud");
        CloudService.ShowSample(null);
        window.ShowConnection(SampleCompany.Connection.Id);
        Shot("connection");

        PrintSettings.Set(DocumentKinds.Invoice, known => known with { Printer = "Brother HL-L2350DW", Source = "2", Copies = 2, WhenIssued = true });
        PrintSettings.Set(DocumentKinds.Order, known => known with { Printer = "Brother HL-L2350DW" });
        var inbox = new InboxFolder { Connection = SampleCompany.Connection.Id, Company = SampleCompany.Id, Path = OperatingSystem.IsMacOS() ? "/Users/anna/Documents/Rechnungen" : @"C:\Users\Anna\Documents\Rechnungen", IsOn = true };
        SettingsService.Update(settings => settings with { Labels = new LabelPrinting { Printer = "Zebra ZD421" }, InboxFolders = [inbox] });
        InboxStore.SaveRun(inbox.Connection, inbox.Company, Moment.AddMinutes(-1));
        foreach (var tab in SettingsTabs)
        {
            window.ShowSettings(tab);
            // the data folder of a typical installation, not the temporary one of the pictures
            window.SettingsPage.DataFolderRow.Description = DataFolder;
            window.SettingsPage.CacheRow.Description = Controls.Formats.Size(2_500_000);
            for (var round = 0; window.SettingsPage.PrintingRows.IsLoading && round < 200; round++)
            {
                Settle(window);
            }

            Shot($"settings-{tab}");
        }

        // The about page tells this machine's system and folder: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = (AboutPage)window.CurrentPage!;
        about.SystemText.Text = (OperatingSystem.IsMacOS() ? "macOS 15.5" : "Microsoft Windows 10.0.26100") + $" ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.DataText.Text = DataFolder;
        Shot("about");

        window.IsExiting = true;
        window.Close();
        SyncService.ShowSample(new SyncStatus(SyncState.None));
        Session.CloseSample();
        AppStore.Delete(removed.Id);
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the background image decoding and animations.</summary>
    private static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
    }

    /// <summary>Pins clock, version and computer name and keeps tokens, policies and autostart in memory.</summary>
    private static IDisposable Isolate()
    {
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 1, MachineName);
        AutostartService.UseInMemoryEntry(false);
        DeviceKeys.UseStoreForTests(MatDesktop.MatTokenStore.InMemory());
        CloudKeys.UseStoreForTests(MatDesktop.MatTokenStore.InMemory());
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CacheKinds.Reset();
        ModulePages.RegisterKinds();
        ModulePages.Register();
        SamplePaper.Use();
        Printing.UseForTests(new MemoryPrinter("Brother HL-L2350DW") { Others = ["Zebra ZD421"], Sources = [new("1", T("Fach 1", "Tray 1")), new("2", T("Fach 2", "Tray 2"))] });
        return new Restore(() =>
        {
            Printing.UseForTests(null);
            PageRegistry.Reset();
            CacheKinds.Reset();
            AccessPolicy.UsePolicyReaderForTests(null);
            DeviceKeys.UseStoreForTests(null);
            CloudKeys.UseStoreForTests(null);
            AutostartService.UseInMemoryEntry(null);
            AppInfo.Pin(null);
            AppClock.Pin(null);
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "MatBiz --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}
