using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Reports;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Domain.Documents;
using MatBiz.Pages;

namespace MatBiz.UiTests;

/// <summary>The main window as a person uses it: the first start, the menu, the settings, the tray option, About, the setup – and the rules of the sources.</summary>
public sealed class WindowTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_first_start_says_that_no_server_is_connected()
    {
        var window = await TestData.WindowAsync();
        Assert.IsType<TodayPage>(window.CurrentPage);
        Assert.True(Shows(window, "Noch kein Server verbunden"));
        Assert.Equal(["Heute", "Verbindungen", "Einstellungen"], window.Menu.Entries.Select(item => item.Label));
        Assert.Empty(window.Menu.Model!.Problems());
        Assert.Equal("Server verbinden", window.CompanySwitch.Text);
        Assert.Equal("Heute", window.Menu.Current?.Label);
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_window_says_MatBiz_and_Desktop_only_under_About()
    {
        AppInfo.Pin("0.1.0", "nightly", buildNumber: 1);
        var window = await TestData.WindowAsync();
        Assert.Equal("MatBiz", window.Title);
        Assert.Equal("MatBiz", window.Menu.AppName);
        Assert.Equal("Version 0.1.0 · nightly", window.Menu.VersionText);
        Assert.True(TitleBarTests.WordMark(window)!.IsEffectivelyVisible);
        foreach (var show in new Action[] { window.ShowToday, window.ShowConnections, () => window.ShowConnection(null), () => window.ShowSettings(), () => window.ShowSettings(SettingsPage.UpdatesTab), () => window.ShowSettings(SettingsPage.AdvancedTab) })
        {
            show();
            await TestData.SettleAsync();
            Assert.DoesNotContain(TextsOf(window), text => text.Contains("Desktop", StringComparison.Ordinal));
        }

        window.ShowAbout();
        await TestData.SettleAsync();
        var system = OperatingSystem.IsMacOS() ? "macOS" : "Windows";
        Assert.Contains($"MatBiz Desktop 0.1.0 · {system}", TextsOf(window));
        Assert.Contains(TextsOf(window), text => text.EndsWith("für Windows und macOS", StringComparison.Ordinal));
        Close(window);
    }

    [AvaloniaFact]
    public async Task The_menu_and_the_keys_lead_to_every_page_and_back()
    {
        var window = await TestData.WindowAsync();
        Click(window.Menu.Find("settings")!);
        await TestData.SettleAsync();
        Assert.IsType<SettingsPage>(window.CurrentPage);
        Assert.Same(window.Menu.Find("settings"), window.Menu.Current);

        window.ShowAbout();
        await TestData.SettleAsync();
        Assert.Null(window.Menu.Current);
        Press(window, Key.Escape);
        await TestData.SettleAsync();
        Assert.IsType<SettingsPage>(window.CurrentPage);
        Press(window, Key.Escape);
        await TestData.SettleAsync();
        Assert.IsType<TodayPage>(window.CurrentPage);

        Press(window, Key.OemComma, Ui.CommandKey.Modifier);
        await TestData.SettleAsync();
        Assert.IsType<SettingsPage>(window.CurrentPage);
        Click(window.Menu.Find("connections")!);
        await TestData.SettleAsync();
        Assert.IsType<ConnectionsPage>(window.CurrentPage);
        window.ShowConnection(null);
        await TestData.SettleAsync();
        Assert.Same(window.Menu.Find("connections"), window.Menu.Current); // the form belongs to the connections
        Press(window, Key.Escape);
        await TestData.SettleAsync();
        Assert.IsType<ConnectionsPage>(window.CurrentPage);
        Press(window, Key.D1, Ui.CommandKey.Modifier);
        await TestData.SettleAsync();
        Assert.IsType<TodayPage>(window.CurrentPage);
        Press(window, Key.B, Ui.CommandKey.Modifier);
        await TestData.SettleAsync();
        Assert.True(window.IsSidebarCollapsed);
        Assert.True(SettingsService.Get().IsSidebarCollapsed);
        Close(window);
    }

    [AvaloniaFact]
    public async Task Anwendung_ins_Tray_minimieren_turned_off_takes_the_tray_icon_away_and_closing_ends_MatBiz()
    {
        var icon = new Avalonia.Controls.TrayIcon();
        Avalonia.Controls.TrayIcon.SetIcons(Avalonia.Application.Current!, [icon]);
        var window = await TestData.WindowAsync();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        try
        {
            // off by default (an ordinary program): no icon, the X ends MatBiz instead of hiding into a tray that is not there
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.ShowSettings();
            await TestData.SettleAsync();
            var page = window.SettingsPage;
            Assert.False(page.TraySwitch.IsChecked);
            Assert.Contains("Schließen beendet MatBiz", page.TrayRow.Description);
            window.Close();
            await TestData.SettleAsync();
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);

            // turned on in Einstellungen › Allgemein: the icon is there, the X only hides
            page.TraySwitch.IsChecked = true;
            await TestData.SettleAsync();
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.CloseToTrayOrExit();
            await TestData.SettleAsync();
            Assert.False(window.IsVisible);
            Assert.Equal(1, exits);

            // off again: the icon goes, the X ends MatBiz
            window.ShowFromTray();
            await TestData.SettleAsync();
            page.TraySwitch.IsChecked = false;
            await TestData.SettleAsync();
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            await TestData.SettleAsync();
            Assert.Equal(2, exits);
            Assert.True(window.IsVisible);
        }
        finally
        {
            Avalonia.Controls.TrayIcon.SetIcons(Avalonia.Application.Current!, []);
            icon.Dispose();
        }

        Close(window);
    }

    [AvaloniaTheory]
    [InlineData(false, WindowCloseReason.ApplicationShutdown)]
    [InlineData(true, WindowCloseReason.ApplicationShutdown)]
    [InlineData(true, WindowCloseReason.OSShutdown)]
    public async Task Logging_off_or_restarting_the_computer_is_never_refused(bool minimizeToTray, WindowCloseReason reason)
    {
        SettingsService.Update(settings => settings with { MinimizeToTray = minimizeToTray });
        var window = await TestData.WindowAsync();
        var (exits, closed) = (0, false);
        window.ExitRequested += (_, _) => exits++;
        window.Closed += (_, _) => closed = true;
        if (minimizeToTray)
        {
            window.CloseToTrayOrExit(); // in the tray: hidden, but still a window of the program
            await TestData.SettleAsync();
            Assert.False(closed);
        }

        // what Avalonia does with every window when the system (or "Beenden" in the Dock) ends the program; one that stays open refuses it. Its own
        // TryShutdown would end the dispatcher of the tests as well.
        typeof(Window).GetMethod("CloseCore", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [reason, /* isProgrammatic */ false, /* ignoreCancel */ false]);
        await TestData.SettleAsync();
        Assert.True(closed);
        Assert.Equal(0, exits);
        TestApp.AssertNoLateErrors();
    }

    [AvaloniaFact]
    public void What_MatBiz_holds_is_released_when_the_system_ends_it()
    {
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        App.Instance.ReleaseAtExitOf(lifetime);
        Database.Open();
        // only the event: ending this lifetime for real would end the dispatcher of the tests as well
        var exit = (EventHandler<ControlledApplicationLifetimeExitEventArgs>)typeof(ClassicDesktopStyleApplicationLifetime)
            .GetField(nameof(lifetime.Exit), BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(lifetime)!;
        exit(lifetime, new ControlledApplicationLifetimeExitEventArgs(0));
        using var free = new FileStream(AppPaths.DatabaseFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None); // Windows: only when nobody has it open
        Assert.False(File.Exists(AppPaths.DatabaseFile + "-wal"));
    }

    [AvaloniaFact]
    public async Task An_error_of_a_handler_fails_the_test_that_caused_it()
    {
        var forgetful = new TestData();
        Dispatcher.UIThread.Post(() => throw new InvalidOperationException("thrown in a handler"));
        await TestData.SettleAsync();
        Assert.Contains("thrown in a handler", Assert.ThrowsAny<Exception>(forgetful.Dispose).Message);
        Assert.Empty(TestApp.LateErrors); // and only that one
    }

    [AvaloniaFact]
    public async Task Resetting_the_settings_asks_first_and_keeps_the_window()
    {
        SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark, MinimizeToTray = true });
        SettingsService.Remember(settings => settings with { IsSidebarCollapsed = true, AttemptedUpdateBuild = 7 });
        var window = await TestData.WindowAsync();
        window.ShowSettings(SettingsPage.AdvancedTab);
        await TestData.SettleAsync();

        Click(window.SettingsPage.ResetButton);
        await TestData.SettleAsync();
        ConfirmDialog.Current!.Answer(false);
        await TestData.SettleAsync();
        Assert.Equal(ThemeChoice.Dark, SettingsService.Get().Theme);

        Click(window.SettingsPage.ResetButton);
        await TestData.SettleAsync();
        ConfirmDialog.Current!.Answer(true);
        await TestData.SettleAsync();
        Assert.Equal((ThemeChoice.System, false, true), (SettingsService.Get().Theme, SettingsService.Get().MinimizeToTray, SettingsService.Get().IsSidebarCollapsed));
        Assert.Equal(7, SettingsService.Get().AttemptedUpdateBuild); // a build that failed stays one
        Assert.True(Shows(window, "Die Einstellungen sind zurückgesetzt."));
        Close(window);
    }

    [Fact]
    public void The_setup_assistant_asks_what_installer_json_offers_with_its_defaults()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var options = Setup.MatBizSetup.Options().ToDictionary(option => option.Key, option => option.IsOn);
        Assert.Equal(new Dictionary<string, bool> { ["autostart"] = false, ["tray"] = false, ["shortcut"] = true, ["updates"] = true }, options);
        Assert.Equal(new InstallChoices(true, false, true, MinimizeToTray: false), Setup.MatBizSetup.Choices(options));
    }

    [AvaloniaFact]
    public async Task Every_page_opens_in_light_and_dark()
    {
        ModulePages.RegisterKinds();
        ModulePages.Register();
        var window = await TestData.WindowAsync();
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Avalonia.Application.Current!.RequestedThemeVariant = theme;
            foreach (var open in new Action[] { Session.CloseSample, () => Session.OpenSample() })
            {
                open();
                foreach (var show in new Action[] { window.ShowToday, window.ShowSearch, window.ShowConnections, window.ShowCloud, () => window.ShowConnection(ConnectionService.Current?.Id) })
                {
                    show();
                    await TestData.SettleAsync(2);
                    Assert.NotNull(window.CaptureRenderedFrame());
                }
            }

            foreach (var (page, show) in ModulePagesOf(window))
            {
                show();
                await TestData.SettleAsync(2);
                Assert.Equal(page, window.CurrentPage?.GetType());
                Assert.NotNull(window.CaptureRenderedFrame());
            }

            foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.PrintingTab, SettingsPage.InboxTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
            {
                window.ShowSettings(tab);
                await TestData.SettleAsync(2);
                Assert.NotNull(window.CaptureRenderedFrame());
            }

            window.ShowAbout();
            await TestData.SettleAsync();
            Assert.NotNull(window.CaptureRenderedFrame());
        }

        Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        Close(window);
    }

    [AvaloniaFact]
    public async Task Every_page_fits_into_the_smallest_window()
    {
        ModulePages.RegisterKinds();
        ModulePages.Register();
        Session.OpenSample();
        AppStore.Save(new Connection { Id = Guid.NewGuid(), ServerUrl = "https://a-server-with-a-long-name.example.com:8443", ServerName = "MatBiz", AccountName = "anna.with.a.long.name@example.com", State = ConnectionState.Lost }, "");
        CloudService.ShowSample(SampleCompany.Cloud with { UserName = "anna.with.a.long.name@a-server-with-a-long-name.example.com" },
            [.. SampleCompany.OfferedServers, new OfferedServer(Guid.NewGuid(), "https://another-server-with-a-very-long-name-that-goes-on.example.com:8443", "MatBiz", null, "")]);
        var window = await TestData.WindowAsync();
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        await TestData.UntilAsync(() => !window.IsLoading);
        foreach (var (name, show) in (IEnumerable<(string, Action)>)
                 [
                     .. ModulePagesOf(window).Select((page, index) => ($"{index:00}-{page.Page.Name}", page.Show)),
                     ("today", window.ShowToday), ("search", () => SearchFor(window, "nord")), ("connections", window.ShowConnections), ("cloud", window.ShowCloud), ("connection", () => window.ShowConnection(SampleCompany.Connection.Id)),
                     ("general", () => window.ShowSettings(SettingsPage.GeneralTab)), ("printing", () => window.ShowSettings(SettingsPage.PrintingTab)), ("inbox", () => window.ShowSettings(SettingsPage.InboxTab)),
                     ("updates", () => window.ShowSettings(SettingsPage.UpdatesTab)),
                     ("advanced", () => window.ShowSettings(SettingsPage.AdvancedTab)), ("about", window.ShowAbout),
                 ])
        {
            show();
            await TestData.SettleAsync();
            Assert.Equal((860, 210), (window.Bounds.Width, window.Menu.Bounds.Width)); // below 900 the menu is narrow
            var cut = window.GetVisualDescendants().OfType<Control>()
                .Where(control => control is (TextBlock or Button or ComboBox or ToggleSwitch) && control.IsEffectivelyVisible)
                .Where(control => control.TranslatePoint(new Point(control.Bounds.Width, 0), window) is { } right && right.X > window.Bounds.Width)
                .Select(control => $"{name}: {control.GetType().Name} {(control as TextBlock)?.Text}");
            Assert.Empty(cut);
            TestData.Keep(window, $"small-{name}");
        }

        Close(window);
    }

    /// <summary>The lists and forms of the modules, of the sample company.</summary>
    internal static IEnumerable<(Type Page, Action Show)> ModulePagesOf(MainWindow window) =>
    [
        (typeof(ContactsPage), () => window.Show(ContactPages.Key)),
        (typeof(LabelPage), () => window.Show(ItemPages.Key, new LabelPage(ItemService.Find(SampleCompany.IdOf(SampleCompany.Turntable))))),
        (typeof(ContactForm), () => window.OpenRecord(ContactService.Type, SampleCompany.IdOf(SampleCompany.Hafenblick))),
        (typeof(AddressForm), () => window.Show(ContactPages.Key, new AddressForm(ContactService.Find(SampleCompany.IdOf(SampleCompany.Hafenblick))!, null))),
        (typeof(PersonForm), () => window.Show(ContactPages.Key, new PersonForm(ContactService.Find(SampleCompany.IdOf(SampleCompany.Hafenblick))!, null, []))),
        (typeof(NoteForm), () => window.Show(ContactPages.Key, new NoteForm(ContactService.Find(SampleCompany.IdOf(SampleCompany.Hafenblick))!))),
        (typeof(ItemsPage), () => window.Show(ItemPages.Key)),
        (typeof(ItemForm), () => window.OpenRecord(ItemService.Type, SampleCompany.IdOf(SampleCompany.Turntable))),
        (typeof(PriceForm), () => window.Show(ItemPages.Key, new PriceForm(ItemService.Find(SampleCompany.IdOf(SampleCompany.Turntable))!))),
        (typeof(DocumentListPage), () => window.Show(DocumentKinds.QuotesKey)),
        (typeof(DocumentListPage), () => window.Show(DocumentKinds.OrdersKey)),
        (typeof(DocumentListPage), () => window.Show(DocumentKinds.InvoicesKey)),
        (typeof(DocumentForm), () => window.OpenRecord(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.OpenOrder))),
        (typeof(DocumentForm), () => window.OpenRecord(DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.LatestInvoice))),
        (typeof(DocumentForm), () => DocumentPages.OpenNew((Control)window.CurrentPage!, DocumentKinds.Quote)),
        (typeof(DocumentLineForm), () => window.Show(DocumentKinds.OrdersKey, new DocumentLineForm(DocumentOf(DocumentKinds.Order, SampleCompany.OpenOrder), null, DocumentLineKind.Item))),
        (typeof(DocumentPartsForm), () => window.Show(DocumentKinds.OrdersKey, new DocumentPartsForm(DocumentOf(DocumentKinds.Order, SampleCompany.ConfirmedOrder), DocumentKinds.Invoice))),
        (typeof(StockPage), () => window.Show(StockService.MenuKey)),
        (typeof(StockBookingForm), () => window.Show(StockService.MenuKey, new StockBookingForm(true, SampleStock.Belt, SampleStock.MainStore))),
        (typeof(StockTransferForm), () => window.Show(StockService.MenuKey, new StockTransferForm(SampleStock.Belt, SampleStock.MainStore))),
        (typeof(StockCountForm), () => window.Show(StockService.MenuKey, new StockCountForm(SampleStock.Belt, SampleStock.MainStore))),
        (typeof(ReorderLevelForm), () => window.Show(StockService.MenuKey, new ReorderLevelForm(SampleStock.Belt))),
        (typeof(MovementsPage), () => window.Show(StockService.MenuKey, new MovementsPage())),
        (typeof(StocktakesPage), () => window.Show(StockService.MenuKey, new StocktakesPage())),
        (typeof(StocktakeStartForm), () => window.Show(StockService.MenuKey, new StocktakeStartForm())),
        (typeof(StocktakeForm), () => window.Show(StockService.MenuKey, new StocktakeForm(SampleStock.OpenStocktake))),
        (typeof(StocktakeCountForm), () => window.Show(StockService.MenuKey, new StocktakeCountForm(SampleStock.OpenStocktake, null))),
        (typeof(DocumentListPage), () => window.Show(DocumentKinds.PurchasesKey)),
        (typeof(DocumentForm), () => window.OpenRecord(DocumentKinds.PurchaseOrder, SampleStock.PartlyReceivedOrder)),
        (typeof(DocumentLineForm), () => window.Show(DocumentKinds.PurchasesKey, new DocumentLineForm(DocumentOf(DocumentKinds.PurchaseOrder, 2074), null, DocumentLineKind.Item))),
        (typeof(ReceiptForm), () => window.Show(DocumentKinds.PurchasesKey, new ReceiptForm(SampleStock.PlacedOrder))),
        (typeof(ReceiptPage), () => window.Show(DocumentKinds.PurchasesKey, new ReceiptPage(new SampleStock().Receipts[0].Id))),
        (typeof(ReorderPage), () => window.Show(DocumentKinds.PurchasesKey, new ReorderPage())),
        (typeof(DocumentListPage), () => window.Show(DocumentKinds.DeliveriesKey)),
        (typeof(DeliveryForm), () => window.OpenRecord(DocumentKinds.Delivery, SampleStock.DraftDelivery)),
        (typeof(DocumentPartsForm), () => window.Show(DocumentKinds.OrdersKey, new DocumentPartsForm(DocumentOf(DocumentKinds.Order, SampleCompany.ConfirmedOrder), DocumentKinds.Delivery))),
        (typeof(ReportsPage), () => window.Show(ReportService.MenuKey)),
        (typeof(ReportViewPage), () => window.Show(ReportService.MenuKey, new ReportViewPage(new ViewDto(SampleReports.Customers, "Kunden im Vergleich", true, true, true, 1, new ViewDefinition(), 1) { Summary = "Umsatz nach Kunde · Dieses Jahr" }))),
        (typeof(OutboxPage), () => Waiting(window).ShowOutbox()),
        (typeof(DocumentComparePage), () => Waiting(window).ShowOutbox(SampleCompany.ConflictEntry)),
        (typeof(DocumentListPage), () => Waiting(window).Show(DocumentKinds.QuotesKey)),
        (typeof(DocumentForm), () => Waiting(window).OpenRecord(DocumentKinds.Quote, SampleCompany.IdOf(SampleCompany.WaitingQuote))),
        (typeof(DocumentForm), () => Waiting(window).OpenRecord(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.ConflictOrder))),
    ];

    /// <summary>With drafts that wait for the server, one in every state.</summary>
    private static MainWindow Waiting(MainWindow window)
    {
        Outbox.ShowSample(SampleCompany.WaitingDrafts());
        return window;
    }

    private static DocumentDto DocumentOf(string type, int number) => DocumentService.Find(SampleCompany.IdOf(number), type)!;

    private static void SearchFor(MainWindow window, string words)
    {
        window.ShowSearch();
        ((SearchPage)window.CurrentPage!).Field.Text = words;
    }

    [AvaloniaFact]
    public async Task The_version_at_the_foot_of_the_menu_opens_about()
    {
        var window = await TestData.WindowAsync();
        Click(window.VersionButton);
        await TestData.SettleAsync();
        Assert.IsType<AboutPage>(window.CurrentPage);
        Close(window);
    }

    [Fact]
    public void No_window_writes_a_colour_of_its_own()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "MatBiz"), "*.*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".axaml")
            .Where(file => !Path.GetRelativePath(Repository.Root, file).Split(Path.DirectorySeparatorChar).Any(folder => folder is "MatDesktop" or "obj" or "bin"));
        var offenders = sources.Where(file => Regex.IsMatch(File.ReadAllText(file), "(Color\\.Parse|Color\\.FromRgb|SolidColorBrush\\(|Brushes\\.|\"#[0-9A-Fa-f]{6}\")")).Select(Path.GetFileName).ToList();
        Assert.Equal(["App.axaml.cs", "LabelView.cs"], offenders); // a label is paper: black on white in every theme

        // the accent stands once: in the call that installs the theme
        var app = File.ReadAllText(Path.Combine(Repository.Root, "src", "MatBiz", "App.axaml.cs"));
        Assert.Single(Regex.Matches(app, "#17b0a7", RegexOptions.IgnoreCase));
        Assert.Contains("MatTheme.Install(this, new MatThemeOptions(\"#17b0a7\"", app);
    }

    [Fact]
    public void The_matdesktop_copy_is_unchanged()
    {
        // MatDesktop is copied from MatDesign (tools/matdesktop-copy.js) in two parts and never edited here: every file has the hash its manifest names, and there is no other.
        var core = CheckCopy(Path.Combine(Repository.Root, "src", "MatBiz.Core", "MatDesktop"));
        var app = CheckCopy(Path.Combine(Repository.Root, "src", "MatBiz", "MatDesktop"));
        Assert.EndsWith("(tools/matdesktop-copy.js --client)", core.Head);
        Assert.EndsWith("(tools/matdesktop-copy.js --no-client)", app.Head);
        Assert.Equal(core.Version, app.Version); // both parts from the same MatDesign
        Assert.Contains("Client/MatDeviceClient.cs", core.Files);
        Assert.Empty(core.Files.Intersect(app.Files));
    }

    private static (string Head, string Version, List<string> Files) CheckCopy(string folder)
    {
        var lines = File.ReadAllLines(Path.Combine(folder, "matdesktop.version"));
        Assert.StartsWith("MatDesktop ", lines[0]);
        var listed = new List<string>();
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            listed.Add(file);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.True(hash == Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))), $"{folder}: {file} was changed: copy it again from MatDesign instead of editing it");
        }

        var present = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/')).Where(file => file != "matdesktop.version");
        Assert.Equal(listed.Order(StringComparer.Ordinal), present.Order(StringComparer.Ordinal));
        return (lines[0], lines[0].Split(' ')[1], listed);
    }

    internal static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });

    /// <summary>The texts a person sees in the window now.</summary>
    private static List<string> TextsOf(Control root) => root.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible)
        .Select(block => block.Text ?? string.Concat(block.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text) ?? [])).ToList();

    private static bool Shows(Control root, string text) => TextsOf(root).Contains(text);

    /// <summary>Closes the window – and nothing a handler threw on the dispatcher went unseen meanwhile.</summary>
    internal static void Close(MainWindow window)
    {
        window.IsExiting = true;
        window.Close();
        TestApp.AssertNoLateErrors();
    }
}
