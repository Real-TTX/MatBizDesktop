using System.Net;
using System.Text.Json.Nodes;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;
using Microsoft.Data.Sqlite;

namespace MatBiz.Tests;

/// <summary>What this computer does not know it does not say, and what became of a draft is never told better than it is.</summary>
public sealed partial class OutboxTests
{
    private const string Invoices = "POST invoicing/invoices";

    /// <summary>The fields the server decides when the words say nothing of them.</summary>
    private static readonly string[] ServersOwn = ["currency", "language", "taxCase", "eInvoiceFormat"];

    /// <summary>What the last call of this name said of these fields; a field it left out is none.</summary>
    private Dictionary<string, string> Said(string call, params string[] fields)
    {
        var body = JsonNode.Parse(Biz.Calls.Last(known => known.Name.StartsWith(call, StringComparison.Ordinal)).Body!)!.AsObject();
        return body.Where(field => fields.Contains(field.Key, StringComparer.OrdinalIgnoreCase) && field.Value is not null).ToDictionary(field => field.Key, field => field.Value!.ToString(), StringComparer.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------------------------------------------------------- what nobody said

    [Fact]
    public async Task What_nobody_said_the_server_decides_also_after_another_edit()
    {
        await Open();
        await GoOfflineAsync();
        var head = await DocumentService.SaveDraftAsync(DocumentKinds.Invoice, null, Input("Boxen") with { DocumentDate = null, Currency = null }, 0, new WriteAttempt());
        var line = await ChangeAsync(head, input => input with { Lines = [.. input.Lines, Line("Stativ")] }); // as the page of a line saves it
        await ChangeAsync(line, input => input with { Subject = "Boxen und Stativ" });
        await GoOnlineAsync();
        Assert.Empty(Said(Invoices, [.. ServersOwn, "documentDate"]));
        Assert.Equal((EInvoiceFormat.Zugferd, 2), (Assert.Single(Documents.All).EInvoiceFormat, Documents.All[0].Lines.Count));
    }

    [Fact]
    public async Task What_somebody_said_stays_after_another_edit()
    {
        await Open();
        await GoOfflineAsync();
        var head = await DocumentService.SaveDraftAsync(DocumentKinds.Invoice, null,
            Input("Boxen") with { Currency = "USD", Language = "en", TaxCase = TaxCaseKeys.ReverseCharge, EInvoiceFormat = EInvoiceFormat.XRechnung }, 0, new WriteAttempt());
        await ChangeAsync(head, input => input with { Subject = "Anders" });
        await GoOnlineAsync();
        var there = Assert.Single(Documents.All);
        Assert.Equal(("USD", "en", TaxCaseKeys.ReverseCharge, EInvoiceFormat.XRechnung, new DateOnly(2026, 12, 14)), (there.Currency, there.Language, there.TaxCase, there.EInvoiceFormat, there.DocumentDate));
    }

    [Fact]
    public async Task A_draft_shows_the_currency_of_the_company_and_leaves_it_to_the_server()
    {
        Biz.CompanyCurrency = "CHF";
        await Open();
        await GoOfflineAsync();
        var draft = await DocumentService.SaveDraftAsync(DocumentKinds.Quote, null, Input("Boxen") with { Currency = null }, 0, new WriteAttempt());
        Assert.Equal(("CHF", "CHF"), (draft.Currency, DocumentService.RowOf(draft.Id)!.Currency));
        await ChangeAsync(draft, input => input with { Subject = "Anders" });
        await GoOnlineAsync();
        Assert.Empty(Said(Quotes, ServersOwn));
    }

    [Fact]
    public async Task Another_customer_does_not_get_what_the_server_said_of_the_one_before()
    {
        await Open();
        var there = Documents.Add(DocumentKinds.Invoice, Input("Boxen") with { ContactId = Guid.NewGuid(), TaxCase = TaxCaseKeys.ReverseCharge, Language = "en", EInvoiceFormat = EInvoiceFormat.XRechnung });
        await SyncService.SyncNowAsync();
        var shown = (await DocumentService.FreshAsync(there.Id, DocumentKinds.Invoice)).Value!;
        await GoOfflineAsync();
        var draft = await ChangeAsync(shown, input => input with
        {
            ContactId = Guid.NewGuid(), Contact = new DocumentPartyDto { Name = "Bar Seeblick", Country = "DE" }, TaxCase = null, Language = null, EInvoiceFormat = null, // as the form does it for a contact without a word of its own
        });
        Assert.Equal((null, null, EInvoiceFormat.None, 19m), (draft.TaxCase, draft.Language, draft.EInvoiceFormat, draft.Totals.Tax));
        await ChangeAsync(draft, input => input with { Subject = "Anders" });
        await GoOnlineAsync();
        Assert.Equal("EUR", Assert.Single(Said("PUT invoicing/invoices", ServersOwn)).Value); // the server said that one of the document itself
        Assert.Equal("Anders", Documents.Find(there.Id).Subject);
    }

    [Fact]
    public async Task A_small_business_sees_no_tax_and_the_server_says_why()
    {
        Biz.IsSmallBusiness = true;
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Boxen");
        Assert.Equal((100m, 0m, 100m), (draft.Totals.Net, draft.Totals.Tax, draft.Totals.Gross));
        Assert.Equal(100m, DocumentService.RowOf(draft.Id)!.GrossTotal);
        Assert.Equal(0m, DocumentService.PercentOf(Input("Boxen"), Line("Kabel")));
        Assert.Equal(19m, DocumentService.PercentOf(Input("Boxen"), Line("Kabel"), isPurchase: true)); // what it buys has the tax of the supplier
        await GoOnlineAsync();
        Assert.Empty(Said(Quotes, "taxCase"));
    }

    [Fact]
    public async Task The_tax_case_a_contact_has_as_a_supplier_is_none_for_a_sale()
    {
        Biz.Records().AddSample();
        Lookups.Start();
        await Open();
        await Until(() => Lookups.NewDocument(DocumentKinds.Quote) is not null);
        var contact = Biz.Records().Contacts.First(known => known.IsCustomer);
        Biz.Records().Store(contact with { TaxCase = TaxCaseKeys.InputReverseCharge });
        await SyncService.SyncNowAsync();
        await GoOfflineAsync();
        Assert.Null((await DocumentService.NewAsync(DocumentKinds.Quote, contact.Id)).TaxCase);
        Biz.Records().Store(contact with { TaxCase = TaxCaseKeys.ReverseCharge });
        await GoOnlineAsync();
        await GoOfflineAsync();
        Assert.Equal(TaxCaseKeys.ReverseCharge, (await DocumentService.NewAsync(DocumentKinds.Quote, contact.Id)).TaxCase);
    }

    [Fact]
    public async Task What_the_server_filled_in_makes_no_conflict()
    {
        await Open();
        var there = Documents.Add(DocumentKinds.Invoice, Input("Alt"));
        await SyncService.SyncNowAsync();
        var shown = (await DocumentService.FreshAsync(there.Id, DocumentKinds.Invoice)).Value!;
        await GoOfflineAsync();
        await ChangeAsync(shown, input => input with { Subject = "Neu", Contact = input.Contact! with { BuyerReference = "04011000-12345-67" }, BuyerReference = null, TaxCase = null });
        Biz.GoOnline();
        Biz.FailNextAfterProcessing();
        Assert.False(await SyncService.SyncNowAsync());
        Documents.Change(there.Id, document => document with { Revision = document.Revision, Lines = [.. document.Lines.Select(line => line with { OwnTaxCase = TaxCaseKeys.Taxable })] }); // the server proposes it with the case
        Notes.ForgetKeys();
        await GoOnlineAsync();
        Assert.Empty(Outbox.Entries());
    }

    [Fact]
    public async Task Without_the_server_nobody_waits_for_the_payment_terms_again()
    {
        Biz.Records().AddSample();
        Lookups.Start();
        await Open();
        await Until(() => Lookups.PaymentTerms is not null);
        await GoOfflineAsync();
        var count = Biz.CallsOf("GET payment-terms").Count;
        Assert.NotEmpty((await DocumentService.PaymentTermsAsync()).Value!);
        Assert.Equal(count, Biz.CallsOf("GET payment-terms").Count);
    }

    [Fact]
    public async Task Another_payment_term_is_known_as_soon_as_the_company_opens()
    {
        Biz.Rights = SampleCompany.Me().Rights;
        await Open();
        Lookups.Start(); // after the sync, as the program does it
        await Until(() => Lookups.PaymentTerms is not null);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await SyncService.SyncNowAsync();
        Documents.Terms = [.. Documents.Terms.Select(term => term with { CashDiscountPercent = 1.5m })];
        var held = Biz.HoldCall("GET changes");
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        Assert.False(SyncService.CanWrite); // the sync has not answered yet, and the terms of before are known
        await Until(() => Lookups.PaymentTerms is { Count: > 0 } terms && terms.All(term => term.CashDiscountPercent == 1.5m));
        held.SetResult();
    }

    // ---------------------------------------------------------------------------------------------------------------- what became of it

    [Fact]
    public async Task A_conflict_found_while_saving_is_no_save_and_the_next_one_does_not_overwrite()
    {
        await Open();
        var there = Documents.Add(DocumentKinds.Quote, Input("Alt"));
        await SyncService.SyncNowAsync();
        var shown = (await DocumentService.FreshAsync(there.Id, DocumentKinds.Quote)).Value!;
        await GoOfflineAsync();
        var mine = await ChangeAsync(shown, input => input with { Subject = "Von mir" });
        await StayBehindAsync();
        Documents.Change(there.Id, document => document with { Subject = "Von Bernd" });
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => ChangeAsync(mine, input => input with { Subject = "Von mir, länger" }));
        Assert.Equal("Von Bernd", Assert.IsType<DocumentDto>(conflict.Current).Subject);
        Assert.Equal("Von mir, länger", Outbox.DocumentOf(Single(OutboxState.Conflict))!.Subject);
        await Assert.ThrowsAsync<ConflictException>(() => ChangeAsync(mine, input => input with { Subject = "Von mir, länger" }));
        Assert.Equal("Von Bernd", Documents.Find(there.Id).Subject);
    }

    /// <summary>The server is back, but it could not take the change yet: it goes on waiting, and the next save sends it at once.</summary>
    private async Task StayBehindAsync()
    {
        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.InternalServerError, "PUT sales/quotes");
        await GoOnlineAsync();
        Biz.Trouble = null;
        Single(OutboxState.Pending);
        Assert.True(SyncService.CanWrite);
    }

    [Fact]
    public async Task A_document_found_deleted_while_saving_is_no_save()
    {
        await Open();
        var there = Documents.Add(DocumentKinds.Quote, Input("Alt"));
        await SyncService.SyncNowAsync();
        var shown = (await DocumentService.FreshAsync(there.Id, DocumentKinds.Quote)).Value!;
        await GoOfflineAsync();
        var mine = await ChangeAsync(shown, input => input with { Subject = "Von mir" });
        await StayBehindAsync();
        Documents.Delete(there.Id);
        Assert.Equal(Outbox.DecideFirst, (await Assert.ThrowsAsync<BusinessException>(() => ChangeAsync(mine, input => input with { Subject = "Länger" }))).Message);
        Assert.Equal("Länger", Outbox.DocumentOf(Single(OutboxState.Conflict))!.Subject);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_page_goes_on_with_a_draft_that_was_sent_again(bool isRefusedAgain)
    {
        await Open();
        await GoOfflineAsync();
        var shown = await NewAsync("Boxen");
        Biz.GoOnline();
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.UnprocessableEntity, Quotes, "required");
        await SyncService.SyncNowAsync();
        var refused = Single(OutboxState.Refused);
        await Outbox.RetryAsync(refused.Id); // the same words with another key, twice
        await Outbox.RetryAsync(Single(OutboxState.Refused).Id);
        Biz.Trouble = isRefusedAgain ? Biz.Trouble : null;
        if (!isRefusedAgain)
        {
            await Outbox.RetryAsync(Single(OutboxState.Refused).Id);
            Assert.Empty(Outbox.Entries());
            Assert.True(Outbox.HasBecome(shown, DocumentService.Find(shown.Id, DocumentKinds.Quote)!));
        }

        await ChangeAsync(shown, input => input with { Subject = "Anders" });
        Assert.Equal("Anders", isRefusedAgain ? Outbox.DocumentOf(Assert.Single(Outbox.Entries()))!.Subject : Assert.Single(Documents.All).Subject);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task A_draft_the_server_stored_and_failed_at_is_looked_for_before_it_goes_again(bool wasWaiting, bool isChanged)
    {
        await Open();
        var attempt = new WriteAttempt();
        DocumentDto? draft = null;
        Biz.FaultsAfterProcessing = 1;
        var words = Input("Boxen", Line("Boxen"), new DocumentLineInput { Kind = DocumentLineKind.Text, Name = "Aufbau am Vormittag", Quantity = 1 }) with
        {
            DiscountPercent = 33.333m, CashDiscountPercent = 2.555m, CashDiscountDays = 7, // the server keeps two places, and of a text its words
        };
        if (wasWaiting)
        {
            await GoOfflineAsync();
            draft = await DocumentService.SaveDraftAsync(DocumentKinds.Quote, null, words, 0, attempt);
            Assert.Equal((33.33m, 2.56m, 0m), (draft.DiscountPercent!.Value, draft.CashDiscountPercent, draft.Lines[1].Quantity)); // as it will be there
            await GoOnlineAsync();
            Assert.NotEmpty(Single(OutboxState.Pending).Error!);
        }
        else
        {
            await Assert.ThrowsAnyAsync<Exception>(() => DocumentService.SaveDraftAsync(DocumentKinds.Quote, null, words, 0, attempt)); // the form keeps it and saves once more
        }

        Assert.Equal("Boxen", Assert.Single(Documents.All).Subject);
        if (isChanged)
        {
            await GoOfflineAsync();
            await (draft is null ? NewAsync("Kabel", attempt: attempt) : ChangeAsync(draft, input => input with { Subject = "Kabel" }));
        }

        await GoOnlineAsync();
        Assert.Equal("Boxen", Assert.Single(Documents.All).Subject);
        Assert.Single(Biz.CallsOf(Quotes)); // a second create would answer with the first one, whatever it says
        if (!isChanged)
        {
            Assert.Empty(Outbox.Entries());
            return;
        }

        var entry = Single(OutboxState.Conflict);
        Assert.Equal(("Kabel", "Boxen"), (Outbox.DocumentOf(entry)!.Subject, Outbox.ServerDocumentOf(entry)!.Subject));
        Assert.NotNull(await Outbox.CreateAsNewAsync(entry.Id));
        Assert.Equal(["Boxen", "Kabel"], Subjects());
    }

    [Fact]
    public async Task Only_the_draft_of_the_question_is_discarded()
    {
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Boxen");
        var asked = Single(OutboxState.Pending);
        await ChangeAsync(draft, input => input with { Subject = "Anders" });
        Assert.Contains("inzwischen geändert", (await Assert.ThrowsAsync<BusinessException>(() => Outbox.DiscardAsync(asked))).Message);
        asked = Single(OutboxState.Pending);
        await GoOnlineAsync();
        Assert.Contains("inzwischen am Server", (await Assert.ThrowsAsync<BusinessException>(() => Outbox.DiscardAsync(asked))).Message);
        Assert.Equal("Anders", Assert.Single(Documents.All).Subject);
    }

    // ---------------------------------------------------------------------------------------------------------------- the file

    [Fact]
    public async Task A_slow_disk_holds_up_nobody_who_only_looks()
    {
        await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        Biz.GoOnline();
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.UnprocessableEntity, Quotes, "required");
        await SyncService.SyncNowAsync();
        var entry = Single(OutboxState.Refused);
        using var isWriting = new ManualResetEventSlim();
        using var mayWrite = new ManualResetEventSlim();
        var wasHeldUp = false;
        OutboxStore.Writing = () =>
        {
            isWriting.Set();
            wasHeldUp |= !mayWrite.Wait(TimeSpan.FromSeconds(10));
        };
        var again = Outbox.RetryAsync(entry.Id); // it comes back at once
        Assert.True(isWriting.Wait(TimeSpan.FromSeconds(20)));
        Assert.Equal(entry, Single(OutboxState.Refused));
        Assert.False(wasHeldUp);
        mayWrite.Set();
        await again;
        OutboxStore.Writing = null;
    }

    [Fact]
    public async Task A_file_that_vanishes_is_written_again_whole()
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Eins");
        File.Delete(FileOf(connection.Id));
        await NewAsync("Zwei");
        await Restart();
        Assert.Equal(["Eins", "Zwei"], Outbox.Entries().Select(entry => Outbox.DocumentOf(entry)!.Subject));
    }

    [Fact]
    public async Task What_is_saved_is_on_the_disk()
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        using var file = new SqliteConnection($"Data Source={FileOf(connection.Id)};Pooling=False");
        file.Open();
        OutboxStore.Prepare(file);
        Assert.Equal(("truncate", "2", "1"), (Ask("journal_mode"), Ask("synchronous"), Ask("fullfsync")));

        string Ask(string pragma)
        {
            using var command = file.CreateCommand();
            command.CommandText = $"PRAGMA {pragma}";
            return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
        }
    }

    [Fact]
    public async Task What_waits_for_a_company_somebody_left_is_not_counted_and_can_be_discarded()
    {
        Biz.Rights = SampleCompany.Me().Rights; // the same ones in every company
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        Assert.Equal((1, 0), (Outbox.CountAll(), Outbox.CountLeft(connection.Id)));
        await Outbox.DiscardLeftAsync(connection.Id); // it is none of those
        Assert.Equal(1, Outbox.Count);
        Biz.GoOnline();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        Biz.Companies = [.. Biz.Companies.Where(company => company.Id != SampleCompany.Id)];
        Biz.LastCompany = SampleCompany.OtherId;
        await ConnectionService.CheckAsync(connection.Id);
        Assert.Equal((0, 1, 1), (Outbox.CountAll(), Outbox.CountLeft(connection.Id), Outbox.CountOf(connection.Id).Count)); // "Trennen" still asks
        await GoOfflineAsync();
        await NewAsync("Hier"); // the ones of the other companies stay
        await Outbox.DiscardLeftAsync(connection.Id);
        Assert.Equal((1, 0, 1), (Outbox.CountAll(), Outbox.CountLeft(connection.Id), Outbox.CountOf(connection.Id).Count));
    }

    [Fact]
    public async Task What_was_given_up_goes_as_soon_as_nothing_holds_it()
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        var folder = Path.GetDirectoryName(FileOf(connection.Id))!;
        using (new FileStream(FileOf(connection.Id), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(await ConnectionService.DisconnectAsync(connection.Id, onlyHere: true, discardsDrafts: true));
            Assert.Equal(0, Outbox.CountOf(connection.Id).Count);
        }

        await SyncService.StopAsync();
        Outbox.Reset();
        OutboxStore.DeleteLeftOver(); // the next start
        Assert.False(Directory.Exists(folder));
        Assert.Empty(Directory.GetFileSystemEntries(AppPaths.OutboxDirectory));
    }

    [Fact]
    public async Task A_new_draft_is_never_taken_for_one_that_was_given_up()
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        var folder = Path.GetDirectoryName(FileOf(connection.Id))!;
        await File.WriteAllTextAsync(folder + ".deleted", ""); // somebody held the files when they were given up, and the program goes on
        Outbox.Reset();
        Assert.Empty(Outbox.Entries());
        await NewAsync("Neu");
        await SyncService.StopAsync();
        Outbox.Reset();
        OutboxStore.DeleteLeftOver();
        await Restart();
        Assert.Equal("Neu", Outbox.DocumentOf(Assert.Single(Outbox.Entries()))!.Subject);
    }

    [Fact]
    public async Task What_was_given_up_goes_before_the_last_sync_ends()
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        var folder = Path.GetDirectoryName(FileOf(connection.Id))!;
        bool? wasCacheThere = null;
        Outbox.Changed += Look;
        try
        {
            await ConnectionService.DisconnectAsync(connection.Id, onlyHere: true, discardsDrafts: true);
        }
        finally
        {
            Outbox.Changed -= Look;
        }

        Assert.True(wasCacheThere); // that one is deleted after the last sync

        void Look(object? sender, EventArgs e) => wasCacheThere = Directory.Exists(folder) ? wasCacheThere : wasCacheThere ?? File.Exists(FileOf(connection));
    }
}
