using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using MatBiz.Contracts.Purchasing;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Pages;
using MatBiz.Platform;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>The settings of the printers, the scanner and the incoming folder, and the notices.</summary>
public sealed class ExtraSettingsTests : RecordWorld
{
    private readonly string _inbox;

    public ExtraSettingsTests()
    {
        SamplePaper.Use();
        Biz.Records().Documents.AddSample();
        Biz.Records().AddStock();
        _inbox = Path.Combine(Data.Folder, "Eingang");
        Directory.CreateDirectory(_inbox);
    }

    public override void Dispose()
    {
        SampleAnswers.Paper = null;
        base.Dispose();
    }

    [AvaloniaFact]
    public async Task The_printing_and_inbox_settings_are_kept_per_computer_and_company()
    {
        Printing.UseForTests(new MemoryPrinter("Büro") { Others = ["Zebra"], Sources = [new("1", "Oben"), new("3", "Unten")], TakesPdf = true });
        var window = await OpenAsync();
        window.ShowSettings(SettingsPage.PrintingTab);
        var printing = window.SettingsPage.PrintingRows;
        await TestData.UntilAsync(() => !printing.IsLoading && printing.LabelPrinter.ItemCount == 3);
        Assert.Equal(["Angebot", "Auftrag", "Rechnung", "Lieferschein", "Bestellung"], printing.Rows.Select(known => known.View.Title));
        var row = printing.Rows.Single(known => known.Type == DocumentKinds.Invoice);
        Assert.False(row.Copies.IsEffectivelyVisible); // without a printer there is nothing more to say
        Choose(row.Printer, "Büro");
        await TestData.UntilAsync(() => row.Source.IsEffectivelyVisible);
        Choose(row.Source, "3");
        row.WhenIssued.IsChecked = true;
        row.Copies.Focus();
        row.Copies.Text = "2";
        printing.LabelPrinter.Focus();
        Choose(printing.LabelPrinter, "Zebra");
        Choose(printing.LabelFormatChoice, "62x29");
        await TestData.SettleAsync();
        TestData.Keep(window, "settings-printing");
        var expected = new DocumentPrinting { Type = DocumentKinds.Invoice, Printer = "Büro", Source = "3", Copies = 2, WhenIssued = true };
        Assert.Equal(expected, PrintSettings.Of(DocumentKinds.Invoice));
        Assert.Null(PrintSettings.Of(DocumentKinds.Quote).Printer);

        row.Copies.Focus();
        row.Copies.Text = "0";
        printing.LabelPrinter.Focus();
        await TestData.SettleAsync();
        Assert.Equal("Gib 1 bis 99 Exemplare an.", printing.Message);
        Assert.Equal(("2", 2), (row.Copies.Text, PrintSettings.Of(DocumentKinds.Invoice).Copies));

        // the folder belongs to the company that is open
        window.ShowSettings(SettingsPage.InboxTab);
        await TestData.SettleAsync();
        var inbox = window.SettingsPage.InboxRows;
        Assert.True(inbox.IsEffectivelyVisible);
        Assert.False(inbox.Switch.IsEnabled); // no folder yet
        inbox.ChooseFolder = () => Task.FromResult<string?>(_inbox);
        WindowTests.Click(inbox.ChooseButton);
        await TestData.UntilAsync(() => InboxFolderService.Folder is { IsOn: true });
        await TestData.SettleAsync();
        Assert.Equal((_inbox, true), (inbox.FolderText, inbox.Switch.IsChecked));
        var first = InboxFolderService.Folder!;

        // everything stands on the disk, for the next start
        SettingsStore.Reset();
        Assert.Equal(expected, PrintSettings.Of(DocumentKinds.Invoice));
        Assert.Equal(new LabelPrinting { Printer = "Zebra", Format = "62x29" }, SettingsService.Get().Labels);
        Assert.Equal(first, InboxFolderService.Folder);

        Biz.Modules = null;
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.SettleAsync();
        Assert.Null(InboxFolderService.Folder);
        Assert.Equal(expected, PrintSettings.Of(DocumentKinds.Invoice)); // the printers belong to the computer
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        Assert.Equal(first, InboxFolderService.Folder);
        WindowTests.Close(window);

        static void Choose(ComboBox box, string key) => box.SelectedItem = box.Items.OfType<ChoiceEntry>().Single(entry => entry.Key == key);
    }

    [AvaloniaFact]
    public async Task A_folder_that_has_files_already_asks_first()
    {
        var window = await OpenAsync();
        File.WriteAllText(Path.Combine(_inbox, "Rechnung.pdf"), "%PDF %%EOF");
        File.WriteAllText(Path.Combine(_inbox, "Bild.png"), "");
        window.ShowSettings(SettingsPage.InboxTab);
        await TestData.SettleAsync();
        var inbox = window.SettingsPage.InboxRows;
        inbox.ChooseFolder = () => Task.FromResult<string?>(_inbox);
        WindowTests.Click(inbox.ChooseButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Contains(SampleCompany.Name, ConfirmDialog.Current!.Message, StringComparison.Ordinal);
        TestData.Keep(ConfirmDialog.Current, "inbox-ask");
        await AnswerAsync(false);
        Assert.Null(InboxFolderService.Folder);
        Assert.Empty(Biz.Imports.Drafts);

        WindowTests.Click(inbox.ChooseButton);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => InboxFolderService.Folder is { IsOn: true });
        WindowTests.Click(inbox.LookButton);
        await TestData.UntilAsync(() => Biz.Imports.Drafts.Count == 1 && inbox.LookButton.IsEnabled);
        Assert.Equal("„Rechnung.pdf“ ist als Entwurf angekommen.", inbox.Message);
        Assert.NotEqual("Noch nie", inbox.RunText);
        TestData.Keep(window, "settings-inbox");
        WindowTests.Close(window);
    }

    private const string Import = "POST " + FakeImports.Path;

    /// <summary>The wrong folder, and it goes through it already: the switch works, and what did not go up yet stays.</summary>
    [AvaloniaFact]
    public async Task Switched_off_while_the_page_looks_through_the_folder_the_rest_stays()
    {
        var window = await OpenAsync();
        InboxFolderService.Set(_inbox, isOn: true);
        foreach (var name in new[] { "a.pdf", "b.pdf", "c.pdf" })
        {
            File.WriteAllText(Path.Combine(_inbox, name), $"%PDF {name} %%EOF");
        }

        window.ShowSettings(SettingsPage.InboxTab);
        await TestData.SettleAsync();
        var inbox = window.SettingsPage.InboxRows;
        var held = Biz.HoldCall(Import);
        WindowTests.Click(inbox.LookButton);
        await TestData.UntilAsync(() => Biz.CallsOf(Import).Count == 1);
        Assert.Equal((false, true, true), (inbox.LookButton.IsEnabled, inbox.ChooseButton.IsEnabled, inbox.Switch.IsEnabled));
        TestData.Keep(window, "settings-inbox-busy");
        inbox.Switch.IsChecked = false;
        await TestData.UntilAsync(() => InboxFolderService.Folder is { IsOn: false });
        held.SetResult();
        await TestData.UntilAsync(() => !InboxFolderService.IsSending && inbox.Message is { Length: > 0 });
        await TestData.SettleAsync();
        Assert.Single(Biz.CallsOf(Import));
        Assert.Equal((false, 2), (inbox.Switch.IsChecked, Directory.GetFiles(_inbox).Length));
        WindowTests.Close(window);
    }

    /// <summary>Counting takes long on a share that sleeps. What the person chose since holds, and the other company gets no folder.</summary>
    [AvaloniaFact]
    public async Task A_choice_that_took_long_never_overrides_a_newer_one()
    {
        var window = await OpenAsync();
        InboxFolderService.Set(_inbox, isOn: false);
        window.ShowSettings(SettingsPage.InboxTab);
        await TestData.SettleAsync();
        var inbox = window.SettingsPage.InboxRows;
        var (counting, count) = (0, new TaskCompletionSource<int>());
        inbox.Count = _ =>
        {
            Interlocked.Increment(ref counting);
            return count.Task.GetAwaiter().GetResult();
        };
        inbox.Switch.IsChecked = true;
        await TestData.UntilAsync(() => counting == 1);
        PrintSettings.Set(DocumentKinds.Invoice, known => known with { Copies = 2 }); // something else changes, and the page is filled anew
        await TestData.SettleAsync();
        Assert.True(inbox.Switch.IsChecked);
        inbox.Switch.IsChecked = false;
        await TestData.SettleAsync();
        count.SetResult(0);
        await TestData.SettleAsync();
        Assert.Equal((false, false), (InboxFolderService.Folder!.IsOn, inbox.Switch.IsChecked));

        count = new TaskCompletionSource<int>();
        inbox.Switch.IsChecked = true;
        await TestData.UntilAsync(() => counting == 2);
        Biz.Modules = null;
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.SettleAsync();
        count.SetResult(0);
        await TestData.SettleAsync();
        Assert.Null(InboxFolderService.Folder);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        Assert.False(InboxFolderService.Folder!.IsOn);
        WindowTests.Close(window);
    }

    /// <summary>The page is gone with its company, so a notice says which files did not go, and where they belonged.</summary>
    [AvaloniaFact]
    public async Task Files_that_stay_behind_when_the_company_changes_are_named()
    {
        NoticeWindows.Start(navigate => { });
        var window = await OpenAsync();
        var page = await ShowAsync<DocumentListPage>(window, DocumentKinds.PurchasesKey);
        var files = new[] { "Erste.pdf", "Zweite.pdf" }.Select(name => Path.Combine(_inbox, name)).ToList();
        files.ForEach(file => File.WriteAllText(file, $"%PDF {file} %%EOF"));
        var held = Biz.HoldCall(Import);
        var taking = page.TakeFilesAsync(files);
        await TestData.UntilAsync(() => Biz.CallsOf(Import).Count == 1);
        Biz.Modules = null;
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        held.SetResult();
        await taking;
        await TestData.UntilAsync(() => Data.Shown.Count == 1);
        var notice = Data.Shown[0].Notice;
        Assert.Equal(("Nicht alle Dateien gingen an " + SampleCompany.Name, true), (notice.Title, notice.IsWarning));
        Assert.Contains("Zweite.pdf: Inzwischen ist eine andere Firma offen.", notice.Text, StringComparison.Ordinal);
        Assert.Single(Biz.CallsOf(Import));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Ending_while_files_go_up_asks_first()
    {
        var window = await OpenAsync();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        var page = await ShowAsync<DocumentListPage>(window, DocumentKinds.PurchasesKey);
        var file = Path.Combine(_inbox, "Rechnung.pdf");
        File.WriteAllText(file, "%PDF %%EOF");
        var held = Biz.HoldCall(Import);
        var taking = page.TakeFilesAsync([file]);
        await TestData.UntilAsync(() => Biz.CallsOf(Import).Count == 1);
        window.Quit();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Equal("Es werden noch Dateien hochgeladen", ConfirmDialog.Current!.Title);
        TestData.Keep(ConfirmDialog.Current, "still-uploading");
        await AnswerAsync(false);
        Assert.Equal(0, exits);
        window.Quit();
        await AnswerAsync(true);
        Assert.Equal(1, exits);
        held.SetResult();
        await taking;
        await SettledAsync(window);
        window.Quit(); // nothing on its way: nobody is asked
        await TestData.UntilAsync(() => exits == 2);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Without_the_module_there_is_no_folder_and_without_the_right_it_is_locked()
    {
        Biz.Rights = [.. SampleCompany.Me().Rights.Where(right => right != PurchasingRights.InvoicesWrite)];
        var window = await OpenAsync();
        window.ShowSettings(SettingsPage.InboxTab);
        await TestData.SettleAsync();
        var inbox = window.SettingsPage.InboxRows;
        Assert.True(inbox.IsEffectivelyVisible);
        Assert.Equal(WriteAccess.NoRight, inbox.LockText);
        Assert.False(inbox.ChooseButton.IsEnabled || inbox.Switch.IsEnabled);

        Biz.Modules = ["contacts", "items", "sales"];
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => !InboxFolderService.IsOffered);
        window.ShowSettings(SettingsPage.InboxTab);
        await TestData.SettleAsync();
        Assert.Null(TopLevel.GetTopLevel(inbox)); // it stands nowhere any more
        Assert.DoesNotContain("Eingangsordner", window.SettingsPage.Tabs.Items.OfType<TabItem>().Where(tab => tab.IsVisible).Select(tab => (string)tab.Header!));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Files_dropped_onto_the_purchases_become_drafts_and_the_notice_leads_to_the_browser()
    {
        NoticeWindows.Start(navigate => { });
        var window = await OpenAsync();
        var page = await ShowAsync<DocumentListPage>(window, DocumentKinds.PurchasesKey);
        var file = Path.Combine(_inbox, "Rechnung.pdf");
        File.WriteAllText(file, "%PDF %%EOF");
        await page.TakeFilesAsync([file]);
        await SettledAsync(window);
        Assert.Equal("„Rechnung.pdf“ ist als Entwurf angekommen.", page.Page.Message.Text);
        Assert.True(File.Exists(file));
        Assert.Empty(Data.Shown);

        // several, and two that do not go: each is named
        Biz.Imports.IsWrong = name => name == "Falsch.pdf";
        var others = new[] { "Zweite.pdf", "Falsch.pdf", "Brief.docx" }.Select(name => Path.Combine(_inbox, name)).ToList();
        others.ForEach(other => File.WriteAllText(other, $"%PDF {other} %%EOF"));
        await page.TakeFilesAsync(others);
        await SettledAsync(window);
        Assert.StartsWith("„Zweite.pdf“ ist als Entwurf angekommen.\nFalsch.pdf: ", page.Page.Message.Text, StringComparison.Ordinal);
        Assert.EndsWith("\nBrief.docx: Nur PDF- und XML-Dateien gehen.", page.Page.Message.Text, StringComparison.Ordinal);
        TestData.Keep(window, "purchases-dropped");
        others.ForEach(File.Delete); // of the test

        // the same from the folder comes up as a notice, and a click on it opens the draft
        NoticeWindows.Start(navigate => navigate(window));
        InboxFolderService.Set(_inbox, isOn: true);
        File.WriteAllText(file, "%PDF another %%EOF");
        await InboxFolderService.RunOnceAsync();
        await TestData.UntilAsync(() => Data.Shown.Count == 1);
        Data.Shown[0].Open();
        await SettledAsync(window);
        Assert.Contains(Biz.Imports.Drafts[2].Document.ToString("D"), Assert.Single(Data.Opened), StringComparison.Ordinal);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_scanner_and_the_notices_have_their_settings()
    {
        var window = await OpenAsync();
        window.ShowSettings(SettingsPage.GeneralTab);
        await TestData.SettleAsync();
        window.SettingsPage.NoticeSwitch.IsChecked = false;
        Assert.False(SettingsService.Get().ShowNotices);
        window.ShowSettings(SettingsPage.AdvancedTab);
        await TestData.SettleAsync();
        window.SettingsPage.ScanLengthChoice.SelectedItem = window.SettingsPage.ScanLengthChoice.Items.OfType<ChoiceEntry>().Single(entry => entry.Key == "8");
        await TestData.SettleAsync();
        Assert.Equal((30, 8), (SettingsService.Get().ScanGapMilliseconds, SettingsService.Get().ScanShortestCode));

        // it holds at once: a code of seven letters is typing now
        var items = await ShowAsync<ItemsPage>(window, ItemPages.Key);
        Scanner.Scan(window, "A-00301");
        await SettledAsync(window);
        Assert.Same(items, window.CurrentPage);
        WindowTests.Close(window);
    }
}
