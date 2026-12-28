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
