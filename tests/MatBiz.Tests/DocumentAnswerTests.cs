using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Sales;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;

namespace MatBiz.Tests;

/// <summary>What an answer of the server changes in a document somebody goes on typing in, and what it leaves alone; and what the program asks and offers beside that, by the rules of the server.</summary>
public sealed class DocumentAnswerTests : SyncWorld
{
    private static readonly DocumentTerms Usual = new(14, 0, 0);

    public DocumentAnswerTests()
    {
        AppClock.Pin(new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local)));
        DocumentService.RegisterKinds();
    }

    private FakeDocuments Documents => Biz.Records().Documents;

    private static DocumentInput Empty => new() { DocumentDate = new DateOnly(2026, 12, 14), PaymentTermDays = 14, IntroText = "vielen Dank" };

    /// <summary>What the server says for a customer: its terms, its tax case, its addresses.</summary>
    private static DocumentInput Its(string name) => Empty with
    {
        ContactId = Guid.NewGuid(), Contact = new DocumentPartyDto { Name = name, BuyerReference = "04011000-" + name }, BillingAddress = new DocumentAddressDto { Name = name, Street = "Kai 1", City = "Kiel", Country = "DE" },
        TaxCase = TaxCaseKeys.Export, Language = "en", PaymentTermDays = 30, CashDiscountPercent = 2, CashDiscountDays = 10, EInvoiceFormat = EInvoiceFormat.XRechnung, IntroText = "thank you",
    };

    // ---------------------------------------------------------------------------------------------------------------- a customer

    [Fact]
    public void The_first_customer_fills_what_nobody_touched()
    {
        var its = Its("Hafen");
        var taken = DocumentAnswers.WithContact(Empty, Empty, its, Usual);
        Assert.Equal(its with { IntroText = "vielen Dank", BuyerReference = "04011000-Hafen" }, taken with { Lines = its.Lines });

        // terms, a due date and a reference somebody typed before the customer stay
        var typed = Empty with { PaymentTermDays = 7, DueDate = new DateOnly(2026, 12, 20), BuyerReference = "eigene" };
        taken = DocumentAnswers.WithContact(typed, typed, its, Usual);
        Assert.Equal((7, 0m, new DateOnly(2026, 12, 20), "eigene"), (taken.PaymentTermDays, taken.CashDiscountPercent, taken.DueDate, taken.BuyerReference));
    }

    [Fact]
    public void A_buyer_reference_typed_before_the_first_customer_makes_an_XRechnung()
    {
        var its = Its("Hafen") with { Contact = new DocumentPartyDto { Name = "Hafen" }, EInvoiceFormat = EInvoiceFormat.Zugferd };
        var typed = Empty with { BuyerReference = "04011000-12345-35", EInvoiceFormat = EInvoiceFormat.XRechnung };
        Assert.Equal((EInvoiceFormat.XRechnung, "04011000-12345-35"), Of(typed, typed, its));
        Assert.Equal((EInvoiceFormat.Zugferd, null), Of(typed with { BuyerReference = null }, typed with { BuyerReference = null }, its));
        Assert.Equal((EInvoiceFormat.None, "04011000-12345-35"), Of(typed, typed with { EInvoiceFormat = EInvoiceFormat.None }, its)); // changed since the question
        Assert.Equal(EInvoiceFormat.Zugferd, Of(typed with { ContactId = Guid.NewGuid() }, typed with { ContactId = Guid.NewGuid() }, its).Format); // the next customer brings its own
        Assert.Null(Of(typed with { EInvoiceFormat = null }, typed with { EInvoiceFormat = null }, its with { EInvoiceFormat = null }).Format); // a type without an e-invoice

        static (EInvoiceFormat? Format, string? Reference) Of(DocumentInput asked, DocumentInput now, DocumentInput its) =>
            DocumentAnswers.WithContact(asked, now, its, Usual) is var taken ? (taken.EInvoiceFormat, taken.BuyerReference) : default;
    }

    [Fact]
    public void The_next_customer_brings_its_own_terms_and_reference()
    {
        var before = Its("Hafen") with { BuyerReference = "04011000-Hafen", DueDate = new DateOnly(2026, 12, 20), PaymentTermDays = 7, Subject = "Kabel", TaxCase = TaxCaseKeys.ReverseCharge };
        var taken = DocumentAnswers.WithContact(before, before, Its("Welle"), Usual);
        Assert.Equal((30, 2m, 10, (DateOnly?)null, "04011000-Welle", TaxCaseKeys.Export, "Kabel"),
            (taken.PaymentTermDays, taken.CashDiscountPercent, taken.CashDiscountDays, taken.DueDate, taken.BuyerReference, taken.TaxCase, taken.Subject));
    }

    [Fact]
    public void What_was_typed_since_the_question_stays()
    {
        var asked = Its("Hafen") with { DueDate = null, TaxCase = TaxCaseKeys.Taxable };
        var lines = new[] { new DocumentLineInput { Id = Guid.NewGuid(), Name = "Kabel" } };
        var now = asked with
        {
            Subject = "Neu", IntroText = "Moin", BuyerReference = "getippt", DueDate = new DateOnly(2027, 1, 5), PaymentTermDays = 21, TaxCase = TaxCaseKeys.ReverseCharge, EInvoiceFormat = EInvoiceFormat.None,
            BillingAddress = asked.BillingAddress! with { Street = "Getippt 9" }, Lines = lines,
        };
        var its = Its("Welle") with { BillingAddress = new DocumentAddressDto { Name = "Welle", Street = "Ufer 2", City = "Plön", Country = "DE" } };
        var taken = DocumentAnswers.WithContact(asked, now, its, Usual);
        Assert.Equal((its.ContactId, "Welle"), (taken.ContactId, taken.Contact!.Name));
        Assert.Equal(("Neu", "Moin", "getippt", new DateOnly(2027, 1, 5), 21, TaxCaseKeys.ReverseCharge, EInvoiceFormat.None),
            (taken.Subject, taken.IntroText, taken.BuyerReference, taken.DueDate, taken.PaymentTermDays, taken.TaxCase, taken.EInvoiceFormat));
        Assert.Equal(("Welle", "Getippt 9", "Plön"), (taken.BillingAddress!.Name, taken.BillingAddress.Street, taken.BillingAddress.City));
        Assert.Same(lines, taken.Lines);
    }

    [Fact]
    public void Without_a_customer_everything_that_came_with_it_goes()
    {
        var before = Its("Hafen") with { BuyerReference = "x", DueDate = new DateOnly(2026, 12, 20), Subject = "Kabel" };
        var none = DocumentAnswers.WithoutContact(before, Usual);
        Assert.Equal((null, null, null, null, null, null, 14, 0m), (none.ContactId, none.Contact, none.BillingAddress, none.TaxCase, none.BuyerReference, none.DueDate, none.PaymentTermDays, none.CashDiscountPercent));
        Assert.Equal("Kabel", none.Subject);
        Assert.Equal(TaxCaseKeys.SmallBusiness, DocumentAnswers.WithoutContact(before with { TaxCase = TaxCaseKeys.SmallBusiness }, Usual).TaxCase);
        Assert.Equal(30, DocumentAnswers.WithoutContact(before, usual: null).PaymentTermDays);
    }

    // ---------------------------------------------------------------------------------------------------------------- prices

    [Fact]
    public void The_price_mode_changes_the_prices_of_the_lines_that_are_there_and_nothing_else()
    {
        DocumentLineInput Line(string name, decimal price) => new() { Id = Guid.NewGuid(), Name = name, Quantity = 1, UnitPrice = price };
        var (first, second, gone) = (Line("A", 100), Line("B", 10), Line("C", 1));
        var asked = Empty with { Lines = [first, second, gone] };
        var answer = asked with { PriceMode = PriceMode.Gross, Subject = "vom Server", Lines = [first with { UnitPrice = 119 }, second with { UnitPrice = 11.90m }, gone with { UnitPrice = 1.19m }] };
        var added = Line("D", 5);
        var turned = DocumentAnswers.WithPriceMode(asked with { Subject = "getippt", Lines = [second, first with { Name = "A2" }, added] }, answer);
        Assert.Equal((PriceMode.Gross, "getippt"), (turned.PriceMode, turned.Subject));
        Assert.Equal([("B", 11.90m), ("A2", 119m), ("D", 5m)], turned.Lines.Select(line => (line.Name!, line.UnitPrice)));
    }

    [Fact]
    public void An_agreed_price_and_a_typed_one_do_not_follow_the_list()
    {
        var (item, other) = (Guid.NewGuid(), Guid.NewGuid());
        var agreed = new DocumentLineInput { ItemId = item, SourceLineId = Guid.NewGuid() };
        Assert.True(DocumentAnswers.IsAgreed(agreed, item));
        Assert.False(DocumentAnswers.IsAgreed(agreed, other)); // another item has a price of its own
        Assert.False(DocumentAnswers.IsAgreed(agreed with { SourceLineId = null }, item));
        Assert.False(DocumentAnswers.IsAgreed(agreed with { ItemId = null }, null));
        Assert.True(DocumentAnswers.IsAgreed(agreed, item, new DocumentLineDto { Id = agreed.SourceLineId!.Value, Name = "Kabel", ItemId = item }));
        Assert.False(DocumentAnswers.IsAgreed(agreed, item, new DocumentLineDto { Id = agreed.SourceLineId!.Value, Name = "Kabel", ItemId = other })); // the order was about another item

        Assert.True(DocumentAnswers.FollowsList(isEmpty: false, 749, 749));
        Assert.False(DocumentAnswers.FollowsList(isEmpty: false, 700, 749));
        Assert.False(DocumentAnswers.FollowsList(isEmpty: true, null, 749)); // somebody emptied it to type
        Assert.True(DocumentAnswers.FollowsList(isEmpty: true, null, null));
        Assert.False(DocumentAnswers.FollowsList(isEmpty: false, 700, null));

        Assert.True(DocumentAnswers.TakesWords("", null) && DocumentAnswers.TakesWords("Kabel ", "Kabel"));
        Assert.False(DocumentAnswers.TakesWords("Mein Kabel", "Kabel") || DocumentAnswers.TakesWords("Mein Kabel", null));
    }

    [Theory]
    [InlineData(TaxCaseKeys.Taxable)]
    [InlineData(TaxCaseKeys.Export)]
    [InlineData(TaxCaseKeys.ReverseCharge)]
    [InlineData(TaxCaseKeys.IntraEuSupply)]
    [InlineData(TaxCaseKeys.SmallBusiness)]
    public void The_price_of_an_item_is_turned_at_the_rate_at_home(string taxCase)
    {
        var item = SampleCompany.Items()[0];
        var day = Empty with { TaxCase = taxCase, Contact = new DocumentPartyDto { Country = "CH" } };
        Assert.Equal(100m, DocumentService.PriceFor(day, item with { SalesPrice = 119, PriceMode = PriceMode.Gross }, [], 1));
        Assert.Equal(119m, DocumentService.PriceFor(day with { PriceMode = PriceMode.Gross }, item with { SalesPrice = 100, PriceMode = PriceMode.Net }, [], 1));
        Assert.Equal(107m, DocumentService.PriceFor(day with { PriceMode = PriceMode.Gross }, item with { SalesPrice = 100, PriceMode = PriceMode.Net, RateClass = TaxRateClasses.Reduced }, [], 1));
        Assert.Equal(100m, DocumentService.PriceFor(day, item with { SalesPrice = 100, PriceMode = PriceMode.Net }, [], 1));
    }

    [Fact]
    public async Task A_small_business_has_one_price_for_net_and_gross()
    {
        Biz.IsSmallBusiness = true;
        await Open();
        Assert.True(Session.Company!.SmallBusiness);
        var item = SampleCompany.Items()[0];
        Assert.Equal(119m, DocumentService.PriceFor(Empty, item with { SalesPrice = 119, PriceMode = PriceMode.Gross }, [], 1));
        Assert.Equal(100m, DocumentService.PriceFor(Empty with { PriceMode = PriceMode.Gross }, item with { SalesPrice = 100, PriceMode = PriceMode.Net }, [], 1));
        Assert.Equal(119m, ItemService.NetPriceOf(119, PriceMode.Gross, TaxRateClasses.Standard));
    }

    [Fact]
    public void The_last_day_of_the_supply_says_the_rate()
    {
        // the profile knows the rates from 2021 on: a day before has none
        var input = Empty with { DocumentDate = new DateOnly(2020, 12, 15), SupplyDate = new DateOnly(2020, 12, 1), SupplyDateTo = new DateOnly(2021, 1, 31) };
        var item = SampleCompany.Items()[0] with { SalesPrice = 119, PriceMode = PriceMode.Gross, RateClass = TaxRateClasses.Standard };
        var line = new DocumentLineInput { Name = "Kabel", Quantity = 1, UnitPrice = 100, RateClass = TaxRateClasses.Standard };
        Assert.Equal((19m, 100m), (DocumentService.PercentOf(input, line), DocumentService.PriceFor(input, item, [], 1)));

        var before = input with { SupplyDateTo = null };
        Assert.Null(DocumentService.PercentOf(before, line));
        Assert.Null(DocumentService.PriceFor(before, item, [], 1));
        Assert.Equal(19m, DocumentService.PercentOf(before with { SupplyDate = null, DocumentDate = new DateOnly(2021, 1, 4) }, line)); // without a day of supply the date of the document
    }

    // ---------------------------------------------------------------------------------------------------------------- the rules of the server

    [Fact]
    public async Task The_lines_of_a_copy_get_ids_here()
    {
        Documents.AddSample();
        await Open();
        var quote = SampleCompany.IdOf(SampleCompany.SentQuote);
        var copy = await DocumentService.NewAsync(DocumentKinds.Quote, copyOf: quote);
        Assert.Equal(2, copy.Lines.Select(line => line.Id).OfType<Guid>().Distinct().Count());
        Assert.DoesNotContain(copy.Lines, line => Documents.Find(quote).Lines.Any(old => old.Id == line.Id));
        var saved = await DocumentService.SaveDraftAsync(DocumentKinds.Quote, null, copy, 0, new WriteAttempt());
        Assert.Equal(copy.Lines.Select(line => line.Id!.Value), saved.Lines.Select(line => line.Id));
    }

    [Fact]
    public async Task A_credit_note_and_the_next_document_need_every_right_the_server_asks_for()
    {
        Documents.AddSample();
        var rights = SampleCompany.Me().Rights.ToList();
        Biz.Rights = rights;
        Documents.Has = right => Biz.Rights.Contains(right);
        await Open();
        var (invoice, order, quote) = (Documents.Find(SampleCompany.IdOf(SampleCompany.LatestInvoice)), Documents.Find(SampleCompany.IdOf(SampleCompany.ConfirmedOrder)), Documents.Find(SampleCompany.IdOf(SampleCompany.SentQuote)));
        Assert.True(DocumentService.CanCredit(DocumentKinds.Invoice));
        Assert.False(DocumentService.CanCredit(DocumentKinds.Order));
        Assert.Equal([DocumentKinds.Invoice], DocumentService.SuccessorsOf(order).Select(next => next.Type));
        Assert.Equal([DocumentKinds.Order], DocumentService.SuccessorsOf(quote).Select(next => next.Type));

        await WithoutAsync("invoicing.write");
        Assert.False(DocumentService.CanCredit(DocumentKinds.Invoice));
        var calls = Biz.Calls.Count;
        var refused = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.CreditAsync(DocumentKinds.Invoice, invoice.Id, null, new WriteAttempt()));
        Assert.Equal((WriteAccess.NoRight, calls), (refused.Message, Biz.Calls.Count));
        Assert.Empty(DocumentService.SuccessorsOf(order));

        await WithoutAsync("sales.quotes.write"); // the order would accept the quote
        Assert.Empty(DocumentService.SuccessorsOf(quote));
        Assert.NotEmpty(DocumentService.SuccessorsOf(quote with { State = QuoteStates.Accepted }));
        await WithoutAsync("sales.orders.read"); // the order opens afterwards
        Assert.Empty(DocumentService.SuccessorsOf(quote with { State = QuoteStates.Accepted }));

        async Task WithoutAsync(string right)
        {
            Biz.Rights = [.. rights.Where(known => known != right)];
            Assert.True(await SyncService.SyncNowAsync());
            Assert.False(Session.Can(right)); // the server began anew, so the program asked who the person is
        }
    }

    [Fact]
    public async Task A_deduction_goes_into_the_next_document_by_its_size()
    {
        var order = Documents.Add(DocumentKinds.Order, Empty with
        {
            Contact = new DocumentPartyDto { Name = "Studio Nordlicht" },
            Lines = [new DocumentLineInput { Name = "Boxen", Quantity = 4, UnitPrice = 100 }, new DocumentLineInput { Name = "Rücknahme", Quantity = -2, UnitPrice = 30 }],
        }, OrderStates.Confirmed);
        await Open();
        var bill = await DocumentService.ConvertAsync(DocumentKinds.Order, order.Id, DocumentKinds.Invoice, [new(order.Lines[0].Id, 4), new(order.Lines[1].Id, 1)], new WriteAttempt());
        Assert.Equal([4m, -1m], bill.Lines.Select(line => line.Quantity));
        Assert.Equal([0m, -1m], (await DocumentService.OpenQuantitiesAsync(order.Id, DocumentKinds.Order, DocumentKinds.Invoice)).Value!.Select(line => line.Open));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.ConvertAsync(DocumentKinds.Order, order.Id, DocumentKinds.Invoice, [new(order.Lines[1].Id, 2)], new WriteAttempt()));
    }

    // ---------------------------------------------------------------------------------------------------------------- paper and files

    [Fact]
    public async Task A_very_long_document_says_how_many_pages_are_missing_and_is_not_printed_in_part()
    {
        Documents.AddSample();
        await Open();
        var id = SampleCompany.IdOf(SampleCompany.LatestInvoice);
        try
        {
            SampleAnswers.PaperPages = _ => 100;
            Assert.Equal((100, 100), (await DocumentService.PrintPagesAsync(id)).Value is { } whole ? (whole.Images.Count, whole.Pages) : default);
            SampleAnswers.PaperPages = _ => 101;
            var pages = (await DocumentService.PagesAsync(SampleCompany.IdOf(427))).Value!;
            Assert.Equal((100, 101), (pages.Images.Count, pages.Pages));
            var calls = Biz.Calls.Count;
            var refused = await Assert.ThrowsAsync<BusinessException>(() => DocumentService.PrintPagesAsync(id));
            Assert.Equal("Der Beleg hat 101 Seiten, druck ihn aus der PDF-Datei.", refused.Message);
            Assert.Equal(calls + 1, Biz.Calls.Count); // the first page says it
        }
        finally
        {
            SampleAnswers.PaperPages = null;
        }
    }

    [Fact]
    public async Task The_files_of_documents_nobody_may_see_any_more_go()
    {
        Documents.AddSample();
        await Open();
        var (invoice, quote) = (SampleCompany.IdOf(SampleCompany.LatestInvoice), SampleCompany.IdOf(SampleCompany.SentQuote));
        Assert.NotNull((await DocumentService.PdfAsync(invoice)).Value);
        Assert.NotNull((await DocumentService.PdfAsync(quote)).Value);
        var folder = SyncService.Open!.Files!;
        Assert.Equal((1, 1), (FilesOf(invoice), FilesOf(quote)));

        // the module goes: the server begins anew and does not name its documents
        Biz.Modules = ["contacts", "items", "sales"];
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal((0, 1), (FilesOf(invoice), FilesOf(quote)));

        Biz.Modules = null;
        Assert.True(await SyncService.SyncNowAsync());
        Assert.NotNull(DocumentService.RowOf(invoice)); // the new right counts already when the documents are looked up
        Assert.Equal(1, FilesOf(quote)); // everything comes anew, and what is still there keeps its file

        int FilesOf(Guid id) => Directory.EnumerateFiles(folder).Count(file => Path.GetFileName(file).StartsWith(id.ToString("D"), StringComparison.Ordinal));
    }

    [Fact]
    public void A_scan_changes_only_its_line_in_the_ones_somebody_moved_meanwhile()
    {
        var (one, two, more) = (new DocumentLineInput { Id = Guid.NewGuid(), Quantity = 1 }, new DocumentLineInput { Id = Guid.NewGuid(), Quantity = 1 }, new DocumentLineInput { Id = Guid.NewGuid(), Quantity = 1 });
        Assert.Equal([two, one with { Quantity = 2 }], DocumentAnswers.WithScanned([two, one], one with { Quantity = 2 }, isNew: false));
        Assert.Equal([two, one, more], DocumentAnswers.WithScanned([two, one], more, isNew: true));
        Assert.Equal([two], DocumentAnswers.WithScanned([two], one with { Quantity = 2 }, isNew: false)); // somebody took it out
    }

    [Fact]
    public async Task What_was_opened_in_other_programs_goes_with_the_connection()
    {
        Documents.AddSample();
        var connection = await Open();
        var first = (await DocumentService.PdfFileAsync(SampleCompany.IdOf(SampleCompany.LatestInvoice)))!;
        var second = (await DocumentService.PdfFileAsync(SampleCompany.IdOf(427)))!;
        Assert.True(File.Exists(first) && File.Exists(second));
        using (new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.None)) // the reader has it open
        {
            await ConnectionService.DisconnectAsync(connection.Id);
            Assert.False(File.Exists(second));
        }

        DocumentFiles.DeleteOpened();
        Assert.False(File.Exists(first));
    }
}
