using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Sales;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Dialogs;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatBiz.Pages;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>The lists, the form and the lines of quotes, orders and invoices as a person uses them, against a server in memory.</summary>
public sealed class DocumentPageTests : RecordWorld
{
    public DocumentPageTests()
    {
        SamplePaper.Use();
        Documents.AddSample();
    }

    private FakeDocuments Documents => Biz.Records().Documents;

    public override void Dispose()
    {
        SampleAnswers.Paper = null;
        base.Dispose();
    }

    // ---------------------------------------------------------------------------------------------------------------- the list

    [AvaloniaFact]
    public async Task The_detail_pane_follows_the_selection_and_hides_on_a_narrow_window()
    {
        var window = await OpenAsync();
        (window.Width, window.Height) = (1320, 860);
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.InvoicesKey);
        Assert.True(list.Split is { IsDetailAvailable: true, IsDetailOpen: true });
        list.List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(SampleCompany.LatestInvoice));
        await SettledAsync(window);
        Assert.Equal(("Rechnung", "RE-2026-0431"), (list.Detail.Pane.Kind, list.Detail.Pane.Title));
        Assert.Equal(1, list.Detail.Page?.Pages);
        Assert.Equal(["Angebot AN-2026-0181", "Auftrag AU-2026-0290", "Rechnung RE-2026-0431"], list.Detail.Steps.Select(step => $"{step.Name} {step.Title}"));
        list.List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(427));
        await SettledAsync(window);
        Assert.Equal("RE-2026-0427", list.Detail.Pane.Title);

        // closed it stays closed until somebody wants it back
        WindowTests.Click(list.Detail.Pane.CloseButton);
        await SettledAsync(window);
        Assert.False(list.Split.IsDetailOpen);
        Assert.True(list.DetailButton.IsVisible);
        WindowTests.Click(list.DetailButton);
        await SettledAsync(window);
        Assert.True(list.Split.IsDetailOpen && !list.DetailButton.IsVisible);

        // a narrow window has the list alone, and nothing is asked for that nobody sees
        window.Width = 1100;
        await SettledAsync(window);
        Assert.False(list.Split.IsDetailAvailable);
        Assert.False(list.DetailButton.IsVisible);
        var calls = Biz.Calls.Count;
        list.List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(428));
        await SettledAsync(window);
        Assert.Equal(calls, Biz.Calls.Count);
        TestData.Keep(window, "invoices-narrow");
        window.Width = 1320;
        await SettledAsync(window);
        Assert.Equal("RE-2026-0428", list.Detail.Pane.Title);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_state_is_looked_for_in_all_periods_and_the_line_below_the_title_says_what_is_open()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.InvoicesKey);
        Assert.Equal((int)DocumentPeriod.Last30Days, list.PeriodChoice.SelectedIndex);
        Assert.EndsWith("3 davon überfällig.", list.Page.Subtitle, StringComparison.Ordinal);
        list.StateChoice.SelectedIndex = 2;
        await SettledAsync(window);
        Assert.Equal((int)DocumentPeriod.All, list.PeriodChoice.SelectedIndex);
        Assert.Equal(["RE-2026-0412", "RE-2026-0405", "RE-2026-0398"], list.List.Matching.Select(row => row.Number));

        // a draft cannot be sent yet, an issued one is sent in the browser
        list.StateChoice.SelectedIndex = 0;
        list.List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(SampleCompany.DraftInvoice));
        await SettledAsync(window);
        Assert.False(list.SendButton.IsEnabled);
        list.List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(SampleCompany.LatestInvoice));
        await SettledAsync(window);
        WindowTests.Click(list.SendButton);
        Assert.Contains("doc%2FSend", Uri.EscapeDataString(Uri.UnescapeDataString(Assert.Single(Data.Opened))), StringComparison.Ordinal);

        // the PDF goes to the program of the system
        WindowTests.Click(list.PdfButton);
        await TestData.UntilAsync(() => Data.Opened.Count == 2);
        Assert.EndsWith("RE-2026-0431.pdf", Data.Opened[1], StringComparison.Ordinal);
        Assert.True(File.Exists(Data.Opened[1]));
        WindowTests.Close(window);
    }
}
