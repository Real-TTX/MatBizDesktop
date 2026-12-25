using System.Text.Json;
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

/// <summary>Quotes, orders, invoices and credit notes: how they come here, what is worked out here and what only the server does.</summary>
public sealed class DocumentTests : SyncWorld
{
    private const string Pdf = "invoicing/invoices";

    public DocumentTests()
    {
        AppClock.Pin(new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local)));
        DocumentService.RegisterKinds();
    }

    private FakeDocuments Documents => Biz.Records().Documents;

    private static DocumentLineInput Line(string name, decimal quantity, decimal price, decimal discount = 0, string rate = TaxRateClasses.Standard, string? taxCase = null) =>
        new() { Name = name, Quantity = quantity, UnitPrice = price, DiscountPercent = discount, RateClass = rate, TaxCase = taxCase, Unit = "Stück" };

    private static DocumentInput Input(params DocumentLineInput[] lines) =>
        new() { DocumentDate = new DateOnly(2026, 12, 14), Currency = "EUR", Contact = new DocumentPartyDto { Name = "Studio Nordlicht", Country = "DE" }, Lines = lines, PaymentTermDays = 14 };

    // ---------------------------------------------------------------------------------------------------------------- how they come here

    [Fact]
    public async Task The_first_sync_reads_the_lists_and_the_second_only_what_changed()
    {
        Documents.AddSample();
        await Open();
        Assert.Equal(Documents.All.Count, DocumentKinds.All.Sum(type => Cache.All<InvoiceListItem>(type.Type).Count));
        Assert.Equal(17, DocumentService.List(DocumentKinds.InvoicesKey).Count);
        Assert.Contains(DocumentService.List(DocumentKinds.InvoicesKey), row => row is { TypeId: DocumentKinds.CreditNote, Number: "GS-2026-0012", GrossTotal: -238m });

        var before = Biz.Calls.Count;
        Documents.Change(SampleCompany.IdOf(SampleCompany.OpenOrder), order => order with { Subject = "Anders" });
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal("Anders", DocumentService.RowOf(SampleCompany.IdOf(SampleCompany.OpenOrder))!.Subject);
        Assert.True(Biz.Calls.Count - before <= 6, string.Join('\n', Biz.Calls.Skip(before).Select(call => call.Name)));

        before = Biz.Calls.Count;
        Assert.True(await SyncService.SyncNowAsync());
        Assert.DoesNotContain(Biz.Calls.Skip(before), call => call.Name.Contains("invoicing", StringComparison.Ordinal) || call.Name.Contains("sales", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_deleted_draft_and_a_document_of_another_type_need_no_page()
    {
        Documents.AddSample();
        await Open();
        Documents.Delete(SampleCompany.IdOf(SampleCompany.DraftInvoice));
        var other = Notes.AddOther("kernel.document"); // a delivery note, say: the lists do not have it
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Null(DocumentService.RowOf(SampleCompany.IdOf(SampleCompany.DraftInvoice)));
        Assert.Null(DocumentService.RowOf(other));

        var before = Biz.Calls.Count;
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["GET changes"], Biz.Calls.Skip(before).Select(call => call.Name).Where(name => name != "GET me")); // nobody asks for it again
    }

    [Theory]
    [InlineData(2)]
    [InlineData(25)] // more than the sync asks for one by one
    public async Task Documents_of_a_new_right_wait_until_the_server_says_who_is_signed_in(int invoices)
    {
        for (var at = 0; at < invoices; at++)
        {
            Documents.Add(DocumentKinds.Invoice, Input(Line("Kabel", 1, 10)));
        }

        var orders = Enumerable.Range(0, 3).Select(_ => Documents.Add(DocumentKinds.Order, Input(Line("Boxen", 1, 100))).Id).ToList();
        var rights = SampleCompany.Me().Rights.ToList();
        Biz.Rights = [.. rights.Where(right => right != "sales.orders.read")];
        await Open();
        Assert.Equal((invoices, 0), Here());

        (Biz.Rights, Biz.Trouble, Biz.TroubleOnly) = (rights, System.Net.HttpStatusCode.ServiceUnavailable, "GET me");
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal((invoices, 0), Here());
        Biz.Trouble = null;
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal((invoices, 3), Here());

        // filled from the beginning before the next sync could notice the new right
        Biz.Rights = [.. rights.Where(right => right != "sales.orders.read")];
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal((invoices, 0), Here());
        Biz.Rights = rights;
        Assert.True(await SyncService.RebuildAsync());
        Assert.Equal((invoices, 3), Here());

        (int Invoices, int Orders) Here() => (Cache.Count<InvoiceListItem>(DocumentKinds.Invoice), orders.Count(id => DocumentService.RowOf(id) is not null));
    }

    [Fact]
    public async Task A_payment_shows_in_the_row_although_the_document_does_not_hold_it()
    {
        Documents.AddSample();
        await Open();
        var id = SampleCompany.IdOf(SampleCompany.LatestInvoice);
        Assert.NotNull((await DocumentService.FreshAsync(id, DocumentKinds.Invoice)).Value); // the whole document is here
        Documents.Pay(id, 1000);
        Assert.True(await SyncService.SyncNowAsync());
        var row = DocumentService.RowOf(id)!;
        Assert.Equal((InvoiceStates.PartiallyPaid, 1000m, 2867.50m), (row.State, row.Paid, row.Open));
        Assert.Equal(InvoiceStates.PartiallyPaid, DocumentService.Find(id, DocumentKinds.Invoice)!.State);
    }

    [Fact]
    public async Task A_list_is_narrowed_and_ordered_here()
    {
        Documents.AddSample();
        await Open();
        IEnumerable<string?> Numbers(DocumentFilter filter) => DocumentService.List(DocumentKinds.InvoicesKey, filter).Select(row => row.Number);
        Assert.Equal(["RE-2026-0398", "RE-2026-0405", "RE-2026-0412"], Numbers(new DocumentFilter(Choice: "overdue", Order: DocumentOrder.Due)));
        Assert.Equal(3, DocumentService.CountAt(DocumentKinds.InvoicesKey));
        Assert.Equal(7, DocumentService.CountAt(DocumentKinds.QuotesKey));
        Assert.Equal(["RE-2026-0431", "RE-2026-0423", null], Numbers(new DocumentFilter("hafenblick", Order: DocumentOrder.Gross)));
        Assert.Equal(["GS-2026-0012"], Numbers(new DocumentFilter(Choice: "creditNote")));
        Assert.DoesNotContain("RE-2026-0405", Numbers(new DocumentFilter(Period: DocumentPeriod.Last30Days)));
        Assert.All(DocumentService.OfContact(SampleCompany.IdOf(SampleCompany.Hafenblick)), row => Assert.Equal("Hotel Hafenblick KG", row.ContactName));
    }

    // ---------------------------------------------------------------------------------------------------------------- the sums

    [Fact]
    public async Task The_client_totals_equal_the_servers_for_every_sample_document()
    {
        Documents.AddSample();
        var small = Documents.Add(DocumentKinds.Invoice, Input(Line("Beratung", 3, 80)) with { TaxCase = TaxCaseKeys.SmallBusiness });
        await Open();
        foreach (var server in Documents.All)
        {
            var sums = DocumentService.TotalsOf(DocumentService.InputOf(server), server.TypeId);
            Assert.Equal((server.Totals.LinesTotal, server.Totals.Discount, server.Totals.Net, server.Totals.Tax, server.Totals.Gross),
                (sums.Totals.LinesTotal, sums.Totals.Discount, sums.Totals.Net, sums.Totals.Tax, sums.Totals.Gross));
            Assert.Equal(server.Totals.CashDiscount?.Payable, sums.CashDiscount?.Payable);
            Assert.Equal(server.Lines.Select(line => line.Amount), DocumentService.InputOf(server).Lines.Select(DocumentService.AmountOf));
        }

        // worked out by hand, so both can not be wrong together
        (decimal, decimal, decimal) Of(int id) => DocumentService.TotalsOf(DocumentService.InputOf(Documents.Find(SampleCompany.IdOf(id))), Documents.Find(SampleCompany.IdOf(id)).TypeId).Totals is var totals ? (totals.Net, totals.Tax, totals.Gross) : default;
        Assert.Equal((1049.58m, 199.42m, 1249.00m), Of(SampleCompany.OpenOrder)); // typed gross, one line with 10 % off
        Assert.Equal((3250m, 617.50m, 3867.50m), Of(SampleCompany.LatestInvoice));
        Assert.Equal((231.89m, 35.62m, 267.51m), Of(420)); // 5 % of 244.10 are 12.21: 161.59 at 19 % and 70.30 at 7 %
        Assert.Equal((2200m, 0m, 2200m), Of(417)); // the customer owes the tax

        var none = DocumentService.TotalsOf(DocumentService.InputOf(small), DocumentKinds.Invoice);
        Assert.Equal((240m, 0m, false), (none.Totals.Gross, none.Totals.Tax, none.ShowsTax));
        Assert.Single(none.Notes);
        Assert.Equal(44m, DocumentService.TotalsOf(DocumentService.InputOf(Documents.Find(SampleCompany.IdOf(417))), DocumentKinds.Invoice).CashDiscount!.Amount); // 2 % of 2,200
    }

    // ---------------------------------------------------------------------------------------------------------------- what the server does

    [Fact]
    public async Task The_server_gives_the_number_and_the_pdf()
    {
        await Open();
        var draft = await DocumentService.SaveDraftAsync(DocumentKinds.Invoice, null, Input(Line("Kopfhörer", 1, 185)), 0, new WriteAttempt());
        Assert.Null(draft.Number);
        Assert.Null(DocumentService.RowOf(draft.Id)!.Number); // it is in the list without a sync
        var issued = await DocumentService.IssueAsync(DocumentKinds.Invoice, draft.Id, draft.Revision, new WriteAttempt());
        Assert.Equal(("RE-2026-0432", DocumentPhase.Issued), (issued.Number, issued.Phase));
        var pdf = (await DocumentService.PdfAsync(draft.Id)).Value!;
        Assert.Equal(("RE-2026-0432.pdf", true), (pdf.FileName, pdf.IsKept));
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(pdf.Content));
    }

    [Fact]
    public async Task An_issued_document_cannot_be_changed_here()
    {
        Documents.AddSample();
        await Open();
        var id = SampleCompany.IdOf(SampleCompany.LatestInvoice);
        var issued = (await DocumentService.FreshAsync(id, DocumentKinds.Invoice)).Value!;
        var before = Biz.Calls.Count;
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.SaveDraftAsync(DocumentKinds.Invoice, id, DocumentService.InputOf(issued) with { Subject = "Anders" }, issued.Revision, new WriteAttempt()));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.DeleteDraftAsync(DocumentKinds.Invoice, id, issued.Revision, new WriteAttempt()));
        Assert.Equal(before, Biz.Calls.Count); // the server was not even asked
        Assert.Equal(issued.Subject, Documents.Find(id).Subject);
    }

    [Fact]
    public async Task Unknown_extension_data_survives_a_save()
    {
        await Open();
        static Dictionary<string, JsonElement> Data(string json) => JsonDocument.Parse(json).RootElement.EnumerateObject().ToDictionary(field => field.Name, field => field.Value.Clone());
        var made = Documents.Add(DocumentKinds.Order, Input(Line("Kabel", 2, 10) with { Extensions = Data("""{"stock":{"reserve":true,"place":"A-3"}}"""), Fields = Data("""{"colour":"red"}""") }) with
        {
            Fields = Data("""{"deliveryDate":"2026-12-18","fromTheFuture":[1,2]}"""), Reference = "4711",
        });
        var here = (await DocumentService.FreshAsync(made.Id, DocumentKinds.Order)).Value!;
        var saved = await DocumentService.SaveDraftAsync(DocumentKinds.Order, here.Id, DocumentService.InputOf(here) with { Subject = "Neu" }, here.Revision, new WriteAttempt());
        Assert.Equal(("Neu", "4711"), (saved.Subject, saved.Reference));
        var after = Documents.Find(made.Id);
        Assert.Equal("[1,2]", after.Fields["fromTheFuture"].GetRawText());
        Assert.Equal("""{"reserve":true,"place":"A-3"}""", after.Lines[0].Extensions["stock"].GetRawText());
        Assert.Equal("red", after.Lines[0].Fields["colour"].GetString());
        Assert.Equal(made.Lines[0].Id, after.Lines[0].Id);
    }

    [Fact]
    public async Task Issuing_and_cancelling_are_refused_offline()
    {
        Documents.AddSample();
        await Open();
        var (draft, issued) = (SampleCompany.IdOf(SampleCompany.DraftInvoice), SampleCompany.IdOf(SampleCompany.LatestInvoice));
        Biz.GoOffline();
        await SyncService.SyncNowAsync();
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.IssueAsync(DocumentKinds.Invoice, draft, 1, new WriteAttempt()));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.CancelAsync(DocumentKinds.Invoice, issued, "Doppelt", 1, new WriteAttempt()));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.CreditAsync(DocumentKinds.Invoice, issued, null, new WriteAttempt()));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.ConvertAsync(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.ConfirmedOrder), DocumentKinds.Invoice, null, new WriteAttempt()));
        Biz.GoOnline();
        await SyncService.SyncNowAsync();
        Assert.Equal((DocumentPhase.Draft, DocumentPhase.Issued), (Documents.Find(draft).Phase, Documents.Find(issued).Phase)); // nothing was kept for later
    }

    [Fact]
    public async Task An_issued_pdf_is_readable_offline_a_draft_is_not()
    {
        Documents.AddSample();
        await Open();
        var (draft, issued) = (SampleCompany.IdOf(SampleCompany.DraftInvoice), SampleCompany.IdOf(SampleCompany.LatestInvoice));
        Assert.NotNull((await DocumentService.PdfAsync(issued)).Value);
        Assert.False((await DocumentService.PdfAsync(draft)).Value!.IsKept);
        Assert.NotNull((await DocumentService.PreviewAsync(issued)).Value);
        Assert.NotNull((await DocumentService.PreviewAsync(draft)).Value);
        Assert.DoesNotContain(Directory.EnumerateFiles(SyncService.Open!.Files!), file => Path.GetFileName(file).StartsWith(draft.ToString("D"), StringComparison.Ordinal));
        var calls = Biz.CallsOf($"GET {Pdf}/{issued:D}/pdf").Count;
        Assert.NotNull((await DocumentService.PdfAsync(issued)).Value);
        Assert.Equal(calls, Biz.CallsOf($"GET {Pdf}/{issued:D}/pdf").Count); // it is here already

        Biz.GoOffline();
        await SyncService.SyncNowAsync();
        Assert.NotNull((await DocumentService.PdfAsync(issued)).Value);
        Assert.Equal(1, (await DocumentService.PreviewAsync(issued)).Value!.Pages);
        Assert.Equal((null, AnswerState.NotReached), await DocumentService.PdfAsync(draft) is var none ? (none.Value, none.State) : default);
        Assert.Null((await DocumentService.PreviewAsync(draft)).Value);
    }

    [Fact]
    public async Task The_same_step_sent_again_makes_no_second_document()
    {
        Documents.AddSample();
        await Open();
        var attempt = new WriteAttempt();
        var count = Documents.All.Count;
        Biz.LostAnswers = 1;
        var order = SampleCompany.IdOf(SampleCompany.ConfirmedOrder);
        var lines = Documents.Find(order).Lines;
        IReadOnlyList<SuccessorLineInput> part = [new(lines[0].Id, 4)];
        try
        {
            await DocumentService.ConvertAsync(DocumentKinds.Order, order, DocumentKinds.Invoice, part, attempt);
        }
        catch (BusinessException)
        {
            await DocumentService.ConvertAsync(DocumentKinds.Order, order, DocumentKinds.Invoice, part, attempt);
        }

        Assert.Equal(count + 1, Documents.All.Count);
        var open = (await DocumentService.OpenQuantitiesAsync(order, DocumentKinds.Order, DocumentKinds.Invoice)).Value!;
        Assert.Equal([(4m, 6m), (0m, 6m)], open.Select(line => (line.Drafted, line.Open)));
        Assert.Equal("RE", (await DocumentService.ChainAsync(order, DocumentKinds.Order)).Value!.Successors.Select(_ => "RE").Single());
    }

    [Fact]
    public async Task An_order_can_be_cancelled_until_something_made_from_it_is_issued()
    {
        await Open();
        var (first, second) = (Order(), Order());
        var draft = await BillAsync(first);
        var issued = await BillAsync(second);
        await DocumentService.IssueAsync(DocumentKinds.Invoice, issued.Id, issued.Revision, new WriteAttempt());
        var cancelled = await DocumentService.RunAsync(DocumentKinds.Order, first.Id, OrderActions.Cancel, first.Revision, "Doppelt", new WriteAttempt());
        Assert.Equal(OrderStates.Cancelled, cancelled.State);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.IssueAsync(DocumentKinds.Invoice, draft.Id, draft.Revision, new WriteAttempt()));
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.RunAsync(DocumentKinds.Order, second.Id, OrderActions.Cancel, second.Revision, "Doppelt", new WriteAttempt()));
        Assert.Equal((OrderStates.Confirmed, DocumentPhase.Draft), (Documents.Find(second.Id).State, Documents.Find(draft.Id).Phase));

        DocumentDto Order() => Documents.Add(DocumentKinds.Order, Input(Line("Boxen", 1, 100)), OrderStates.Confirmed);
        static Task<DocumentDto> BillAsync(DocumentDto order) => DocumentService.ConvertAsync(DocumentKinds.Order, order.Id, DocumentKinds.Invoice, null, new WriteAttempt());
    }

    [Fact]
    public async Task Cancelling_an_invoice_writes_its_counter_document()
    {
        Documents.AddSample();
        await Open();
        var id = SampleCompany.IdOf(427);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.CancelAsync(DocumentKinds.Invoice, id, " ", 1, new WriteAttempt()));
        var cancelled = await DocumentService.CancelAsync(DocumentKinds.Invoice, id, "Doppelt geschrieben", 1, new WriteAttempt());
        Assert.Equal((InvoiceStates.Cancelled, "Doppelt geschrieben"), (cancelled.State, cancelled.StateReason));
        var counter = Assert.Single((await DocumentService.ChainAsync(id, DocumentKinds.Invoice)).Value!.Counters);
        Assert.Equal(-1785m, counter.Gross);
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Contains(DocumentService.List(DocumentKinds.InvoicesKey), row => row.Id == counter.Id);
    }

    [Fact]
    public async Task What_lies_beside_the_documents_goes_with_the_connection()
    {
        Documents.AddSample();
        var connection = await Open();
        await DocumentService.PdfAsync(SampleCompany.IdOf(SampleCompany.LatestInvoice));
        var folder = SyncService.Open!.Files!;
        Assert.NotEmpty(Directory.EnumerateFiles(folder));
        await ConnectionService.DisconnectAsync(connection.Id);
        Assert.False(Directory.Exists(folder));
    }
}
