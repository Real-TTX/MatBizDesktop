using System.Net;
using Avalonia.Headless.XUnit;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;
using MatBiz.Pages;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>The pages never say more than is true: about what became of a draft, about prices and about whom something belongs to.</summary>
public sealed partial class OutboxPageTests
{
    private static Task<DocumentDto> DraftAsync(string subject = "Bar") => DocumentService.SaveDraftAsync(DocumentKinds.Quote, null,
        new DocumentInput { DocumentDate = AppClock.Today, Currency = "EUR", Subject = subject, Contact = new DocumentPartyDto { Name = "Bar", Country = "DE" } }, 0, new WriteAttempt());

    [AvaloniaFact]
    public async Task A_conflict_found_while_saving_is_not_called_saved_and_the_input_stays()
    {
        var window = await OpenAsync();
        var id = SampleCompany.IdOf(SampleCompany.ConflictOrder);
        var form = await FormAsync(window, DocumentKinds.Order, id);
        await GoOfflineAsync(window);
        form.SubjectBox.Text = "Von mir";
        await SaveAsync(window, form);
        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.InternalServerError, "PUT sales/orders"); // it goes on waiting, though the server is back
        await GoOnlineAsync(window);
        Biz.Trouble = null;
        Assert.Single(Outbox.Entries(OutboxState.Pending));
        Documents.Change(id, document => document with { Subject = "Von Bernd" });
        form.SubjectBox.Text = "Von mir, länger";
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => Outbox.Entries(OutboxState.Conflict).Count == 1);
        await SettledAsync(window);
        await TestData.UntilAsync(() => form.SaveButton.IsEnabled);
        Assert.DoesNotContain(TextsOf(form), text => text.StartsWith("Gespeichert", StringComparison.Ordinal) || text.StartsWith("Ohne Netz gespeichert", StringComparison.Ordinal));
        Assert.Equal("Von mir, länger", form.SubjectBox.Text);
        TestData.Keep(window, "outbox-form-conflict-while-saving");
        WindowTests.Click(form.SaveButton);
        await SettledAsync(window);
        Assert.Equal("Von Bernd", Documents.Find(id).Subject);
        Assert.Equal("Von mir, länger", Outbox.DocumentOf(Assert.Single(Outbox.Entries()))!.Subject);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task What_is_typed_into_a_draft_that_was_sent_again_is_saved_onto_it()
    {
        var window = await OpenAsync();
        var id = SampleCompany.IdOf(193);
        var form = await FormAsync(window, DocumentKinds.Quote, id);
        await GoOfflineAsync(window);
        form.SubjectBox.Text = "Eins";
        await SaveAsync(window, form);
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.UnprocessableEntity, "PUT sales/quotes", "required");
        await GoOnlineAsync(window);
        form.SubjectBox.Text = "Zwei";
        await TestData.SettleAsync();
        await Outbox.RetryAsync(Assert.Single(Outbox.Entries(OutboxState.Refused)).Id);
        await SettledAsync(window);
        Biz.Trouble = null;
        await Outbox.RetryAsync(Assert.Single(Outbox.Entries(OutboxState.Refused)).Id);
        await SettledAsync(window);
        await TestData.UntilAsync(() => form.WaitingBar.Text is null && form.SaveButton.IsEnabled);
        Assert.Null(form.Conflict.Text);
        Assert.Equal(("Eins", "Zwei"), (Documents.Find(id).Subject, form.SubjectBox.Text));
        await SaveAsync(window, form);
        Assert.Equal("Zwei", Documents.Find(id).Subject);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Another_company_never_sees_the_comparison_of_this_one()
    {
        var window = await OpenAsync();
        var (_, entry) = await ConflictAsync(window);
        window.ShowOutbox(entry.Id);
        await SettledAsync(window);
        var page = Assert.IsType<DocumentComparePage>(window.CurrentPage);
        Assert.NotEmpty(page.Rows);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.SettleAsync(4);
        await SettledAsync(window);
        Assert.Same(page, window.CurrentPage); // it belongs to no menu entry of a company
        Assert.Empty(page.Rows);
        Assert.False(page.NewButton.IsEnabled || page.DiscardButton.IsEnabled);
        Assert.Contains(TextsOf(page), text => text.StartsWith("Das gehört zu ", StringComparison.Ordinal));
        Assert.DoesNotContain(TextsOf(page), text => text.Contains("verworfen", StringComparison.Ordinal) || text.Contains("Von mir", StringComparison.Ordinal));
        TestData.Keep(window, "outbox-compare-other-company");
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await TestData.SettleAsync(4);
        await SettledAsync(window);
        await TestData.UntilAsync(() => page.Rows.Count > 0 && page.NewButton.IsEnabled);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Signed_off_the_drafts_that_wait_are_still_told()
    {
        var window = await OpenAsync();
        await GoOfflineAsync(window);
        await DraftAsync();
        window.ShowOutbox();
        await SettledAsync(window);
        Biz.RemoveDevice();
        Biz.GoOnline();
        await SyncService.SyncNowAsync();
        Assert.Equal(SyncState.Lost, SyncService.Status.State);
        await TestData.UntilAsync(() => window.SyncState.DraftsText == "1 Entwurf wartet");
        Assert.True(window.SyncState.AreDraftsStuck);
        window.ShowOutbox();
        await SettledAsync(window);
        var page = Assert.IsType<OutboxPage>(window.CurrentPage);
        await TestData.UntilAsync(() => TextsOf(page).Contains("1 Entwurf wartet, melde dich neu an."));
        Assert.DoesNotContain("Alles ist übertragen.", TextsOf(page));
        TestData.Keep(window, "outbox-page-signed-off");
        WindowTests.Click(page.SignInButton);
        await SettledAsync(window);
        Assert.IsType<ConnectionForm>(window.CurrentPage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Every_difference_has_a_row_and_what_the_server_decides_is_none()
    {
        var window = await OpenAsync();
        var there = Documents.Add(DocumentKinds.Invoice, new DocumentInput
        {
            DocumentDate = AppClock.Today, Currency = "EUR", Subject = "Lautsprecher", Contact = new DocumentPartyDto { Name = "Stadt Seeberg", Country = "DE" }, EInvoiceFormat = EInvoiceFormat.Zugferd, BuyerReference = "04011000-1",
            BillingAddress = new DocumentAddressDto { Name = "Stadt Seeberg", City = "Seeberg", Country = "DE" }, DiscountPercent = 5,
            Lines = [new DocumentLineInput { Name = "Boxen", Quantity = 1, UnitPrice = 100, RateClass = TaxRateClasses.Standard }, new DocumentLineInput { Name = "Kabel", Quantity = 1, UnitPrice = 10, RateClass = TaxRateClasses.Standard }],
        });
        await SyncService.SyncNowAsync();
        var shown = (await DocumentService.FreshAsync(there.Id, DocumentKinds.Invoice)).Value!;
        await GoOfflineAsync(window);
        await DocumentService.SaveDraftAsync(DocumentKinds.Invoice, there.Id, DocumentService.InputOf(shown) with { TaxCase = null }, shown.Revision, new WriteAttempt(), shown);
        Documents.Change(there.Id, document => document with
        {
            EInvoiceFormat = EInvoiceFormat.XRechnung, BuyerReference = "04011000-2", DiscountLabel = "Treue", BillingAddress = document.BillingAddress! with { NameLine2 = "Kulturamt" },
            Lines = [document.Lines[1] with { Position = 1, RateClass = "reduced" }, document.Lines[0] with { Position = 2, OwnTaxCase = TaxCaseKeys.ReverseCharge }],
        });
        await GoOnlineAsync(window);
        var entry = Assert.Single(Outbox.Entries(OutboxState.Conflict));
        window.ShowOutbox(entry.Id);
        await SettledAsync(window);
        var page = Assert.IsType<DocumentComparePage>(window.CurrentPage);
        var different = page.Rows.Where(row => row.IsDifferent && row.Section != "Summen").Select(row => row.Label).ToList();
        Assert.Equal(["Rechnungsanschrift", "E-Rechnung", "Leitweg-ID", "Bezeichnung des Rabatts", "Position 1", "Position 2", "Reihenfolge"], different);
        Assert.Equal(("Entscheidet der Server", false), page.Rows.Where(row => row.Label == "Steuerfall").Select(row => (row.Mine, row.IsDifferent)).Single());
        TestData.Keep(window, "outbox-compare-invoice");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_difference_without_a_row_is_named_all_the_same()
    {
        var window = await OpenAsync();
        var id = SampleCompany.IdOf(SampleCompany.ConflictOrder);
        await FormAsync(window, DocumentKinds.Order, id);
        await GoOfflineAsync(window);
        var shown = DocumentService.Find(id, DocumentKinds.Order)!;
        await DocumentService.SaveDraftAsync(DocumentKinds.Order, id, DocumentService.InputOf(shown), shown.Revision, new WriteAttempt(), shown);
        Documents.Change(id, document => document with { Language = "fr" });
        await GoOnlineAsync(window);
        window.ShowOutbox(Assert.Single(Outbox.Entries(OutboxState.Conflict)).Id);
        await SettledAsync(window);
        Assert.Equal("Weitere Angaben", Assert.Single(Assert.IsType<DocumentComparePage>(window.CurrentPage).Rows, row => row.IsDifferent).Label);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Offline_a_new_line_asks_the_server_for_nothing()
    {
        var window = await OpenAsync();
        var draft = Documents.Find(SampleCompany.IdOf(193));
        await FormAsync(window, DocumentKinds.Quote, draft.Id);
        await GoOfflineAsync(window);
        var line = new DocumentLineForm(DocumentService.Find(draft.Id, DocumentKinds.Quote)!, null, DocumentLineKind.Item);
        window.Show(DocumentKinds.QuotesKey, line);
        await SettledAsync(window);
        line.ItemPicker!.Pick(new PickEntry(Turntable, "Plattenspieler PS-200", ""));
        await SettledAsync(window);
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => Outbox.Count == 1);
        Assert.DoesNotContain(Biz.Calls, call => call.Name.EndsWith("/prices", StringComparison.Ordinal));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_price_of_another_quantity_is_no_base_price()
    {
        var window = await OpenAsync();
        var there = Documents.Add(DocumentKinds.Quote, new DocumentInput
        {
            DocumentDate = AppClock.Today, Currency = "EUR", Contact = new DocumentPartyDto { Name = "Bar", Country = "DE" },
            Lines = [new DocumentLineInput { Name = "Plattenspieler PS-200", ItemId = Turntable, Quantity = 100, UnitPrice = 699, RateClass = TaxRateClasses.Standard, Unit = "Stück" }],
        });
        await SyncService.SyncNowAsync();
        await FormAsync(window, DocumentKinds.Quote, there.Id);
        await GoOfflineAsync(window);
        var shown = DocumentService.Find(there.Id, DocumentKinds.Quote)!;
        var line = new DocumentLineForm(shown, shown.Lines[0].Id, DocumentLineKind.Item);
        window.Show(DocumentKinds.QuotesKey, line);
        await SettledAsync(window);
        line.QuantityBox.Text = "1";
        await SettledAsync(window);
        Assert.Equal("Den Preis für diese Menge kennt nur der Server, trag ihn ein.", line.PriceNote);
        TestData.Keep(window, "outbox-line-other-quantity");
        WindowTests.Click(line.SaveButton);
        await SettledAsync(window);
        Assert.Same(line, window.CurrentPage);
        Assert.Equal(0, Outbox.Count);
        line.PriceBox.Text = "749";
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => Outbox.Count == 1);
        Assert.Equal((1m, 749m), Outbox.DocumentOf(Outbox.Entries()[0])!.Lines.Select(saved => (saved.Quantity, saved.UnitPrice)).Single());
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_draft_that_arrives_while_the_question_stands_there_is_not_deleted_at_the_server()
    {
        var window = await OpenAsync();
        await GoOfflineAsync(window);
        var draft = await DraftAsync();
        var form = await FormAsync(window, DocumentKinds.Quote, draft.Id);
        WindowTests.Click(form.DeleteButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Empty(Outbox.Entries());
        await AnswerAsync(true);
        await SettledAsync(window);
        Assert.Equal(draft.Id, Documents.Find(draft.Id).Id);
        await TestData.UntilAsync(() => TextsOf(form).Contains("Der Entwurf ist inzwischen am Server."));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_new_draft_that_is_refused_is_not_announced()
    {
        var window = await OpenAsync();
        var (_, entry) = await ConflictAsync(window);
        window.ShowOutbox();
        await SettledAsync(window);
        var page = Assert.IsType<OutboxPage>(window.CurrentPage);
        page.Table.SelectedItem = entry;
        await SettledAsync(window);
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.UnprocessableEntity, "POST sales/orders", "required");
        WindowTests.Click(page.NewButton);
        await TestData.UntilAsync(() => Outbox.Entries(OutboxState.Refused).Count == 1);
        await SettledAsync(window);
        Assert.DoesNotContain(OutboxViews.MadeNew, TextsOf(page));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_document_deleted_at_the_server_is_called_deleted()
    {
        var window = await OpenAsync();
        var id = SampleCompany.IdOf(SampleCompany.ConflictOrder);
        var form = await FormAsync(window, DocumentKinds.Order, id);
        await GoOfflineAsync(window);
        form.SubjectBox.Text = "Von mir";
        await SaveAsync(window, form);
        form.SubjectBox.Text = "Von mir, länger"; // so the page stays as it is
        await TestData.SettleAsync();
        Documents.Delete(id);
        await GoOnlineAsync(window);
        await TestData.UntilAsync(() => form.WaitingBar.Text == "Deine Änderung ist nicht übertragen, der Beleg ist am Server gelöscht.");
        TestData.Keep(window, "outbox-form-deleted");

        var other = new DocumentForm(DocumentKinds.Order, id);
        window.Show(DocumentKinds.OrdersKey, other);
        if (ConfirmDialog.Current is not null)
        {
            await AnswerAsync(true); // what was typed goes
        }

        await SettledAsync(window);
        await TestData.UntilAsync(() => TextsOf(other).Contains("Er ist am Server gelöscht, deine Fassung wartet unter „Nicht übertragen“."));
        TestData.Keep(window, "outbox-form-missing");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_page_of_a_deleted_document_follows_the_decision()
    {
        var window = await OpenAsync();
        var id = SampleCompany.IdOf(SampleCompany.ConflictOrder);
        var form = await FormAsync(window, DocumentKinds.Order, id);
        await GoOfflineAsync(window);
        form.SubjectBox.Text = "Von mir";
        await SaveAsync(window, form);
        window.ShowToday();
        Documents.Delete(id);
        await GoOnlineAsync(window);
        form = await FormAsync(window, DocumentKinds.Order, id);
        await TestData.UntilAsync(() => TextsOf(form).Contains("Vergleichen"));
        Assert.Equal("Auftrag", form.Page.Title); // it is no new one
        window.ShowOutbox(Assert.Single(Outbox.Entries()).Id);
        await SettledAsync(window);
        WindowTests.Click(Assert.IsType<DocumentComparePage>(window.CurrentPage).DiscardButton);
        await AnswerAsync(true);
        await SettledAsync(window);
        Assert.Same(form, window.CurrentPage);
        await TestData.UntilAsync(() => TextsOf(form).Contains("Er ist gelöscht."));
        Assert.DoesNotContain("Vergleichen", TextsOf(form));
        Assert.Equal("Auftrag", form.Page.Title);
        TestData.Keep(window, "outbox-form-decided");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Signed_off_a_file_nobody_can_read_is_still_told()
    {
        var window = await OpenAsync();
        await GoOfflineAsync(window);
        await DraftAsync();
        var folder = Path.Combine(AppPaths.OutboxDirectory, ConnectionService.Current!.Id.ToString("D"));
        var file = Assert.Single(Directory.GetFiles(folder, "*.db"));
        File.Move(file, file + ".aside-1"); // it was damaged and lies beside
        Outbox.Reset();
        Biz.RemoveDevice();
        Biz.GoOnline();
        await SyncService.SyncNowAsync();
        Assert.Equal(SyncState.Lost, SyncService.Status.State);
        window.ShowOutbox();
        await SettledAsync(window);
        var page = Assert.IsType<OutboxPage>(window.CurrentPage);
        await TestData.UntilAsync(() => TextsOf(page).Contains("Hier liegen Entwürfe, die sich nicht lesen lassen, melde dich neu an."));
        Assert.DoesNotContain("Alles ist übertragen.", TextsOf(page));
        Assert.DoesNotContain("Ordner öffnen", TextsOf(page));
        Assert.True(page.SignInButton.IsVisible);
        await TestData.UntilAsync(() => window.SyncState.DraftsText == "Nicht übertragen");
        Assert.True(window.SyncState.AreDraftsStuck);
        TestData.Keep(window, "outbox-page-signed-off-unclear");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_end_promises_no_time()
    {
        var window = await OpenAsync();
        NoticeWindows.Start(_ => { });
        await GoOfflineAsync(window);
        await DraftAsync();
        EndingHint.End(window, () => { });
        await TestData.SettleAsync();
        Assert.Equal("Er bleibt auf diesem Computer.", Assert.Single(Data.Shown).Notice.Text);
        EndingHint.Finish();
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Drafts_of_a_company_somebody_left_can_be_discarded()
    {
        var window = await OpenAsync();
        await GoOfflineAsync(window);
        await DraftAsync();
        Biz.GoOnline();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        var id = ConnectionService.Current!.Id;
        window.ShowConnection(id);
        await SettledAsync(window);
        var form = Assert.IsType<ConnectionForm>(window.CurrentPage);
        Assert.Null(form.LeftText); // it waits for a company that can be opened
        Biz.Companies = [.. Biz.Companies.Where(company => company.Id != SampleCompany.Id)];
        Biz.LastCompany = SampleCompany.OtherId;
        await ConnectionService.CheckAsync(id);
        await TestData.UntilAsync(() => form.LeftText == "1 Entwurf gehört zu einer Firma, in der du nicht mehr bist.");
        TestData.Keep(window, "outbox-connection-left");
        WindowTests.Click(form.DiscardLeftButton);
        await AnswerAsync(false);
        Assert.Equal(1, Outbox.CountOf(id).Count);
        WindowTests.Click(form.DiscardLeftButton);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => form.LeftText is null);
        Assert.Equal(0, Outbox.CountOf(id).Count);
        WindowTests.Close(window);
    }
}
