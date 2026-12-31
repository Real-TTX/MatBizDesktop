using System.Net;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;
using Microsoft.Data.Sqlite;

namespace MatBiz.Tests;

/// <summary>The drafts that are written without the server: how they wait, how they get there, and what never does.</summary>
public sealed partial class OutboxTests : SyncWorld
{
    private const string Quotes = "POST sales/quotes";

    public OutboxTests()
    {
        AppClock.Pin(new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local)));
        ContactService.RegisterKinds();
        ItemService.RegisterKinds();
        DocumentService.RegisterKinds();
        PurchasingService.RegisterKinds();
    }

    private FakeDocuments Documents => Biz.Records().Documents;

    private static DocumentLineInput Line(string name, decimal quantity = 1, decimal price = 100) => new() { Name = name, Quantity = quantity, UnitPrice = price, RateClass = TaxRateClasses.Standard, Unit = "Stück" };

    private static DocumentInput Input(string subject, params DocumentLineInput[] lines) => new()
    {
        DocumentDate = new DateOnly(2026, 12, 14), Currency = "EUR", Subject = subject, Contact = new DocumentPartyDto { Name = "Studio Nordlicht", Country = "DE" }, Lines = lines.Length > 0 ? lines : [Line("Kabel")],
        PaymentTermDays = 14,
    };

    private static Task<DocumentDto> NewAsync(string subject, string type = DocumentKinds.Quote, WriteAttempt? attempt = null, params DocumentLineInput[] lines) =>
        DocumentService.SaveDraftAsync(type, null, Input(subject, lines), 0, attempt ?? new WriteAttempt());

    private static Task<DocumentDto> ChangeAsync(DocumentDto shown, Func<DocumentInput, DocumentInput> change, WriteAttempt? attempt = null) =>
        DocumentService.SaveDraftAsync(shown.TypeId, shown.Id, change(DocumentService.InputOf(shown)), shown.Revision, attempt ?? new WriteAttempt(), shown);

    private async Task GoOfflineAsync()
    {
        Biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        Assert.Equal(SyncState.Offline, SyncService.Status.State);
    }

    private async Task GoOnlineAsync()
    {
        Biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
    }

    private static OutboxEntry Single(OutboxState state)
    {
        var entry = Assert.Single(Outbox.Entries());
        Assert.Equal(state, entry.State);
        return entry;
    }

    private static string FileOf(Guid connection, Guid? company = null) => Path.Combine(AppPaths.OutboxDirectory, connection.ToString("D"), (company ?? SampleCompany.Id).ToString("D") + ".db");

    private List<string?> Subjects(string type = DocumentKinds.Quote) => [.. Documents.All.Where(document => document.TypeId == type).Select(document => document.Subject).Order()];

    // ---------------------------------------------------------------------------------------------------------------- waiting and arriving

    [Fact]
    public async Task A_draft_written_offline_is_sent_once_when_the_server_is_back()
    {
        await Open();
        await GoOfflineAsync();
        Assert.True(SyncService.CanSaveDraft(DocumentKinds.Quote));
        Assert.False(SyncService.CanWrite);
        var draft = await NewAsync("Boxen", lines: [Line("Boxen", 2, 100), Line("Kabel", 1, 10)]);

        // it stands in the list as any other, with its own name, its sums and no number
        var row = Assert.Single(DocumentService.List(DocumentKinds.QuotesKey));
        Assert.Equal((draft.Id, "Studio Nordlicht", 249.90m, null), (row.Id, row.ContactName, row.GrossTotal, row.Number));
        Assert.Equal("Entwurf vom 14.12., 09:47", DocumentService.NumberOf(row));
        Assert.Equal("Wartet auf Abgleich", DocumentService.LookOf(row).Name);
        Assert.Equal(draft, DocumentService.Find(draft.Id, DocumentKinds.Quote));
        Assert.Equal(draft, (await DocumentService.FreshAsync(draft.Id, DocumentKinds.Quote)).Value);
        Assert.Empty(draft.Actions);
        var entry = Single(OutboxState.Pending);
        Assert.Equal((draft.Id, OutboxOperation.Create, 0, 1), (entry.RecordId, entry.Operation, entry.Attempts, Outbox.Count));

        var told = 0;
        Outbox.Changed += Count;
        await GoOnlineAsync();
        Outbox.Changed -= Count;
        Assert.True(told > 0);
        Assert.Empty(Outbox.Entries());
        var there = Assert.Single(Documents.All);
        Assert.Equal((draft.Id, "Boxen", 249.90m), (there.Id, there.Subject, there.Totals.Gross));
        Assert.Equal(draft.Lines.Select(line => line.Id), there.Lines.Select(line => line.Id)); // the pages know them by these
        Assert.Equal(entry.Id.ToString("D"), Assert.Single(Biz.CallsOf(Quotes)).IdempotencyKey);
        row = Assert.Single(DocumentService.List(DocumentKinds.QuotesKey));
        Assert.Equal(there.Number, row.Number);
        Assert.Equal(1, DocumentService.Find(draft.Id, DocumentKinds.Quote)!.Revision);

        await SyncService.SyncNowAsync();
        Assert.Single(Biz.CallsOf(Quotes));

        void Count(object? sender, EventArgs e) => Interlocked.Increment(ref told);
    }

    [Fact]
    public async Task A_lost_answer_is_retried_with_the_same_key_and_makes_one_document()
    {
        await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        Biz.GoOnline();
        Biz.FailNextAfterProcessing();
        Assert.False(await SyncService.SyncNowAsync());
        Assert.Single(Documents.All); // the server worked, and nobody heard of it
        var entry = Single(OutboxState.Sent);
        await GoOnlineAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Single(Documents.All);
        Assert.Equal([entry.Id.ToString("D"), entry.Id.ToString("D")], Biz.CallsOf(Quotes).Select(call => call.IdempotencyKey));
        Assert.Equal(Biz.CallsOf(Quotes)[0].Body, Biz.CallsOf(Quotes)[1].Body);
    }

    [Theory]
    [InlineData(OutboxOperation.Create, false)]
    [InlineData(OutboxOperation.Update, false)]
    [InlineData(OutboxOperation.Create, true)] // and the server does not know the key any more: a day has passed
    [InlineData(OutboxOperation.Update, true)]
    public async Task A_restart_between_sending_and_the_answer_makes_one_document(OutboxOperation operation, bool isKeyForgotten)
    {
        await Open();
        Documents.AddSample();
        await SyncService.SyncNowAsync();
        var count = Documents.All.Count;
        var before = (await DocumentService.FreshAsync(SampleCompany.IdOf(SampleCompany.DraftInvoice), DocumentKinds.Invoice)).Value!;
        await GoOfflineAsync();
        var isNew = operation == OutboxOperation.Create;
        if (isNew)
        {
            await NewAsync("Boxen");
        }
        else
        {
            await ChangeAsync(before, input => input with { Subject = "Geändert", Lines = [.. input.Lines, Line("Kabel", 1.0000m, 10.50m)] });
        }

        Biz.GoOnline();
        Biz.FailNextAfterProcessing();
        Assert.False(await SyncService.SyncNowAsync());
        var sent = Single(OutboxState.Sent);
        Biz.GoOffline();
        await Restart();
        Assert.Equal(sent, Single(OutboxState.Sent));
        if (isKeyForgotten)
        {
            Notes.ForgetKeys();
        }

        await GoOnlineAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Equal(count + (isNew ? 1 : 0), Documents.All.Count);
        var after = Documents.Find(sent.RecordId);
        Assert.Equal(isNew ? ("Boxen", 1) : ("Geändert", before.Revision + 1), (after.Subject, after.Revision)); // done once
        Assert.Equal(after.Revision, DocumentService.Find(after.Id, after.TypeId)!.Revision);
        Assert.Equal(2, Biz.Calls.Count(call => call.IdempotencyKey == sent.Id.ToString("D")));
    }

    [Fact]
    public async Task The_answer_of_a_first_try_does_not_hide_what_somebody_changed_since()
    {
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Boxen");
        Biz.GoOnline();
        Biz.FailNextAfterProcessing();
        await SyncService.SyncNowAsync();
        Documents.Change(draft.Id, document => document with { Subject = "Von Bernd" });
        await GoOnlineAsync(); // the key still says "Boxen", revision 1
        Assert.Equal("Von Bernd", DocumentService.Find(draft.Id, DocumentKinds.Quote)!.Subject);
        Assert.Equal("Von Bernd", DocumentService.RowOf(draft.Id)!.Subject);

        // and one that was deleted since is gone here too
        await GoOfflineAsync();
        var second = await NewAsync("Kabel");
        Biz.GoOnline();
        Biz.FailNextAfterProcessing();
        await SyncService.SyncNowAsync();
        Documents.Delete(second.Id);
        await GoOnlineAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Null(DocumentService.RowOf(second.Id));
    }

    [Fact]
    public async Task Several_edits_before_sending_are_one_entry_with_a_new_key()
    {
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Eins");
        var first = Single(OutboxState.Pending);
        draft = await ChangeAsync(draft, input => input with { Subject = "Zwei" });
        var second = Single(OutboxState.Pending);
        Assert.Equal((first.RecordId, first.CreatedAt), (second.RecordId, second.CreatedAt));
        Assert.NotEqual(first.Id, second.Id);
        await ChangeAsync(draft, input => input); // the same words are the same call
        Assert.Equal(second.Id, Single(OutboxState.Pending).Id);
        await GoOnlineAsync();
        Assert.Equal("Zwei", Assert.Single(Documents.All).Subject);
        Assert.Equal(second.Id.ToString("D"), Assert.Single(Biz.CallsOf(Quotes)).IdempotencyKey);
    }

    [Fact]
    public async Task A_sent_entry_cannot_be_edited_until_its_outcome_is_known()
    {
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Boxen");
        Biz.GoOnline();
        Biz.FailNextAfterProcessing();
        await SyncService.SyncNowAsync();
        var sent = Single(OutboxState.Sent);
        await GoOfflineAsync();
        Assert.Equal(Outbox.IsSent, (await Assert.ThrowsAsync<BusinessException>(() => ChangeAsync(draft, input => input with { Subject = "Anders" }))).Message);
        Assert.Equal(sent, Single(OutboxState.Sent));
        await GoOnlineAsync();
        var saved = await ChangeAsync(draft, input => input with { Subject = "Anders" }); // the form still shows what it had: that is what arrived
        Assert.Equal(("Anders", 2L), (saved.Subject, saved.Revision));
        Assert.Equal("Anders", Assert.Single(Documents.All).Subject);
    }

    [Fact]
    public async Task Nothing_is_done_with_an_entry_whose_call_is_on_its_way()
    {
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Boxen");
        Biz.GoOnline();
        var held = Biz.HoldCall(Quotes);
        var run = SyncService.SyncNowAsync();
        await Until(() => Biz.CallsOf(Quotes).Count == 1);
        var entry = Single(OutboxState.Sent);
        Assert.True(Outbox.IsOnTheWay(entry));
        await Assert.ThrowsAsync<BusinessException>(() => Outbox.DiscardAsync(entry));
        await Assert.ThrowsAsync<BusinessException>(() => ChangeAsync(draft, input => input with { Subject = "Anders" }));
        var again = Outbox.RetryAsync(entry.Id);
        held.SetResult();
        await Task.WhenAll(run, again);
        Assert.Empty(Outbox.Entries());
        Assert.Single(Documents.All);
        Assert.Single(Biz.CallsOf(Quotes));
    }

    [Fact]
    public async Task A_save_whose_answer_got_lost_waits_with_its_own_key()
    {
        await Open();
        Biz.LostAnswers = 2; // the one of the program's own second try too
        var draft = await NewAsync("Boxen");
        var entry = Single(OutboxState.Sent);
        Assert.Equal(draft.Id, entry.RecordId);
        Assert.All(Biz.CallsOf(Quotes), call => Assert.Equal(entry.Id.ToString("D"), call.IdempotencyKey));
        await GoOnlineAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Equal(draft.Id, Assert.Single(Documents.All).Id);
    }

    [Fact]
    public async Task The_way_that_breaks_in_the_moment_of_saving_loses_nothing()
    {
        await Open();
        Biz.GoOffline(); // the program does not know it yet
        Assert.True(SyncService.CanWrite);
        var attempt = new WriteAttempt();
        var draft = await NewAsync("Boxen", attempt: attempt);
        Single(OutboxState.Pending);
        await DocumentService.SaveDraftAsync(DocumentKinds.Quote, draft.Id, DocumentService.InputOf(draft) with { Subject = "Zwei" }, draft.Revision, attempt, draft); // the same form goes on
        Assert.Equal(1, Outbox.Count);
        await GoOnlineAsync();
        Assert.Equal("Zwei", Assert.Single(Documents.All).Subject);
    }

    // ---------------------------------------------------------------------------------------------------------------- what the server does not take

    [Fact]
    public async Task A_draft_changed_on_the_server_meanwhile_is_a_conflict_and_both_versions_stay()
    {
        await Open();
        var there = Documents.Add(DocumentKinds.Quote, Input("Alt"));
        await SyncService.SyncNowAsync();
        var shown = (await DocumentService.FreshAsync(there.Id, DocumentKinds.Quote)).Value!;
        await GoOfflineAsync();
        await ChangeAsync(shown, input => input with { Subject = "Von mir" });
        Documents.Change(there.Id, document => document with { Subject = "Von Bernd" });
        await GoOnlineAsync();
        var entry = Single(OutboxState.Conflict);
        Assert.Equal("Von Bernd", Documents.Find(there.Id).Subject);
        Assert.Equal(("Von mir", "Von Bernd"), (Outbox.DocumentOf(entry)!.Subject, Outbox.ServerDocumentOf(entry)!.Subject));
        Assert.Equal("Von Bernd", DocumentService.RowOf(there.Id)!.Subject); // the lists show what counts
        await SyncService.SyncNowAsync();
        Assert.Single(Biz.Calls, call => call.Name.StartsWith("PUT", StringComparison.Ordinal)); // nobody tries it again by itself
        await Assert.ThrowsAsync<BusinessException>(() => Outbox.RetryAsync(entry.Id));

        // twice pressed it is one new draft
        var made = await Task.WhenAll(Outbox.CreateAsNewAsync(entry.Id), Outbox.CreateAsNewAsync(entry.Id));
        Assert.Single(made, id => id is not null);
        await SyncService.SyncNowAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Equal(["Von Bernd", "Von mir"], Subjects());
        Assert.Empty(Documents.All[0].Lines.Select(line => line.Id).Intersect(Documents.All[1].Lines.Select(line => line.Id)));
    }

    [Fact]
    public async Task While_a_conflict_waits_the_document_is_changed_at_the_server_only()
    {
        await Open();
        var there = Documents.Add(DocumentKinds.Quote, Input("Alt"));
        await SyncService.SyncNowAsync();
        var shown = (await DocumentService.FreshAsync(there.Id, DocumentKinds.Quote)).Value!;
        await GoOfflineAsync();
        await ChangeAsync(shown, input => input with { Subject = "Von mir" });
        Documents.Change(there.Id, document => document with { Subject = "Von Bernd" });
        await GoOnlineAsync();
        var entry = Single(OutboxState.Conflict);
        var now = DocumentService.Find(there.Id, DocumentKinds.Quote)!;
        Assert.Equal("Drittens", (await ChangeAsync(now, input => input with { Subject = "Drittens" })).Subject);
        Assert.Equal(entry, Single(OutboxState.Conflict));
        await GoOfflineAsync();
        Assert.Equal(Outbox.DecideFirst, (await Assert.ThrowsAsync<BusinessException>(() => ChangeAsync(DocumentService.Find(there.Id, DocumentKinds.Quote)!, input => input with { Subject = "Viertens" }))).Message);
        await Outbox.DiscardAsync(entry);
        Assert.Empty(Outbox.Entries());
        Assert.Equal("Drittens", DocumentService.RowOf(there.Id)!.Subject);
    }

    [Theory]
    [InlineData(OutboxOperation.Update)]
    [InlineData(OutboxOperation.Create)]
    public async Task A_document_that_was_deleted_at_the_server_can_only_become_a_new_one(OutboxOperation operation)
    {
        await Open();
        DocumentDto draft;
        if (operation == OutboxOperation.Update)
        {
            var there = Documents.Add(DocumentKinds.Quote, Input("Alt"));
            await SyncService.SyncNowAsync();
            var shown = (await DocumentService.FreshAsync(there.Id, DocumentKinds.Quote)).Value!;
            await GoOfflineAsync();
            draft = await ChangeAsync(shown, input => input with { Subject = "Von mir" });
            Documents.Delete(there.Id);
            await GoOnlineAsync();
        }
        else
        {
            await GoOfflineAsync();
            draft = await NewAsync("Von mir");
            Biz.GoOnline();
            (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode, Biz.TroubleField) = (HttpStatusCode.UnprocessableEntity, Quotes, "invalid", "Id"); // as the real server says it
            Assert.True(await SyncService.SyncNowAsync());
            Biz.Trouble = null;
        }

        var entry = Single(OutboxState.Conflict);
        Assert.True(entry.IsGone);
        Assert.Null(Outbox.ServerDocumentOf(entry));
        Assert.Equal("Von mir", Outbox.DocumentOf(entry)!.Subject); // the words are not lost
        var made = await Outbox.CreateAsNewAsync(entry.Id);
        await SyncService.SyncNowAsync();
        Assert.NotEqual(draft.Id, made);
        Assert.Equal((made!.Value, "Von mir"), (Assert.Single(Documents.All).Id, Documents.All[0].Subject));
    }

    [Fact]
    public async Task A_refused_draft_keeps_the_reason_and_does_not_block_the_next_one()
    {
        await Open();
        await GoOfflineAsync();
        var first = await NewAsync("Eins", DocumentKinds.Order);
        await NewAsync("Zwei");
        Biz.GoOnline();
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode, Biz.TroubleField) = (HttpStatusCode.UnprocessableEntity, "POST sales/orders", "required", "Subject");
        Assert.True(await SyncService.SyncNowAsync());
        var entry = Single(OutboxState.Refused);
        Assert.Equal(first.Id, entry.RecordId);
        Assert.NotEmpty(entry.Error!);
        Assert.Equal("Subject", entry.Field);
        Assert.Equal("Zwei", Assert.Single(Documents.All).Subject);
        await SyncService.SyncNowAsync();
        Assert.Single(Biz.CallsOf("POST sales/orders")); // it waits for the person

        // corrected or sent again it goes with another key: the old one says no for a day
        Biz.Trouble = null;
        await Outbox.RetryAsync(entry.Id);
        Assert.Empty(Outbox.Entries());
        Assert.Equal(2, Biz.CallsOf("POST sales/orders").Select(call => call.IdempotencyKey).Distinct().Count());
        Assert.Equal(first.Id, Assert.Single(Documents.All, document => document.TypeId == DocumentKinds.Order).Id);
    }

    [Fact]
    public async Task A_refused_draft_can_be_corrected()
    {
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Eins");
        Biz.GoOnline();
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.UnprocessableEntity, Quotes, "required");
        await SyncService.SyncNowAsync();
        Biz.Trouble = null;
        var refused = Single(OutboxState.Refused);
        Assert.Equal("Nicht angenommen", DocumentService.LookOf(DocumentService.RowOf(draft.Id)!).Name);
        var saved = await ChangeAsync(DocumentService.Find(draft.Id, DocumentKinds.Quote)!, input => input with { Subject = "Besser" });
        Assert.Equal(("Besser", 1L), (saved.Subject, saved.Revision)); // the server is there, so it went at once
        Assert.Empty(Outbox.Entries());
        Assert.NotEqual(refused.Id.ToString("D"), Biz.CallsOf(Quotes)[^1].IdempotencyKey);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "trouble")]
    [InlineData(HttpStatusCode.ServiceUnavailable, null)] // a proxy before a server that is just starting
    [InlineData(HttpStatusCode.RequestEntityTooLarge, null)]
    public async Task An_error_of_the_server_is_no_answer_about_the_draft(HttpStatusCode status, string? code)
    {
        await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        await NewAsync("Danach", DocumentKinds.Order);
        Biz.GoOnline();
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (status, Quotes, code);
        await SyncService.SyncNowAsync();
        var entry = Assert.Single(Outbox.Entries()); // the other one went
        Assert.True(entry is { IsWaiting: true, Error.Length: > 0 });
        Assert.True(SyncService.CanWrite); // one call that fails does not take the server away
        Biz.Trouble = null;
        await GoOnlineAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Equal(2, Documents.All.Count);
    }

    [Fact]
    public async Task A_call_the_server_still_works_on_is_asked_about_again()
    {
        await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        Biz.GoOnline();
        Notes.SlowCalls = 1;
        await SyncService.SyncNowAsync();
        Single(OutboxState.Sent);
        Assert.Empty(Documents.All);
        Notes.FinishSlow();
        await SyncService.SyncNowAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Single(Documents.All);
    }

    // ---------------------------------------------------------------------------------------------------------------- places

    [Fact]
    public async Task The_outbox_survives_a_restart_and_a_cache_rebuild()
    {
        var connection = await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Boxen");
        var entry = Single(OutboxState.Pending);
        await Restart();
        Assert.Equal(entry, Single(OutboxState.Pending));
        Assert.Equal("Boxen", DocumentService.RowOf(draft.Id)!.Subject);
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.TooManyRequests, Quotes, "rate_limited"); // it does not get there yet
        await GoOnlineAsync();
        await SyncService.RebuildAsync();
        Assert.Equal((entry.Id, entry.Json, OutboxState.Pending), (Single(OutboxState.Pending).Id, Outbox.Entries()[0].Json, Outbox.Entries()[0].State));
        Assert.Equal("Boxen", DocumentService.RowOf(draft.Id)!.Subject);
        Assert.True(File.Exists(FileOf(connection.Id)));
        Biz.Trouble = null;
        await SyncService.SyncNowAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Single(Documents.All);
    }

    [Fact]
    public async Task A_server_set_up_anew_gets_the_draft_all_the_same()
    {
        await Open();
        var there = Documents.Add(DocumentKinds.Quote, Input("Alt"));
        await SyncService.SyncNowAsync();
        var shown = (await DocumentService.FreshAsync(there.Id, DocumentKinds.Quote)).Value!;
        await GoOfflineAsync();
        await ChangeAsync(shown, input => input with { Subject = "Von mir" });
        await NewAsync("Neu");
        Documents.Delete(there.Id); // the backup is older than the document
        Notes.StartAgain(new NoteDto(Guid.NewGuid(), 1, "Anfang"));
        Notes.ForgetKeys();
        await GoOnlineAsync();
        Assert.True(Single(OutboxState.Conflict).IsGone);
        Assert.Equal(["Neu"], Subjects());
    }

    [Fact]
    public async Task An_entry_goes_only_to_the_company_it_was_made_in()
    {
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Boxen");
        Biz.GoOnline();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await SyncService.SyncNowAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Null(DocumentService.RowOf(draft.Id));
        Assert.Empty(Biz.CallsOf(Quotes));
        Assert.Equal(1, Outbox.CountAll()); // the end of the program still counts it
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await SyncService.SyncNowAsync();
        Assert.Equal(SampleCompany.Id.ToString("D"), Assert.Single(Biz.CallsOf(Quotes)).Company);
        Assert.Empty(Biz.Records(SampleCompany.OtherId).Documents.All);
        Assert.Single(Documents.All);
    }

    [Fact]
    public async Task A_late_answer_never_lands_in_another_company()
    {
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Boxen");
        Biz.GoOnline();
        var held = Biz.HoldCall(Quotes);
        var run = SyncService.SyncNowAsync();
        await Until(() => Biz.CallsOf(Quotes).Count == 1);
        var choose = ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        held.SetResult();
        await Task.WhenAll(run, choose);
        await SyncService.SyncNowAsync();
        Assert.Null(DocumentService.RowOf(draft.Id));
        Assert.Empty(Outbox.Entries());
        Assert.Empty(Biz.Records(SampleCompany.OtherId).Documents.All);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await SyncService.SyncNowAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Equal(draft.Id, Assert.Single(Documents.All).Id);
        Assert.NotNull(DocumentService.RowOf(draft.Id));
    }

    [Fact]
    public async Task A_form_of_another_company_saves_nothing_here()
    {
        await Open();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        var attempt = new WriteAttempt();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await SyncService.SyncNowAsync();
        await GoOfflineAsync();
        Assert.True(SyncService.CanSaveDraft(DocumentKinds.Quote)); // a form that is opened here could
        Assert.Equal(Records.OfAnotherCompany.Message, (await Assert.ThrowsAsync<BusinessException>(() => NewAsync("Boxen", attempt: attempt))).Message);
        Assert.Equal(0, Outbox.CountAll());
    }

    [Fact]
    public async Task Without_the_right_or_the_module_the_words_stay_and_the_reason_is_told()
    {
        await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        Biz.GoOnline();
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.Forbidden, Quotes, "forbidden");
        await SyncService.SyncNowAsync();
        Assert.NotEmpty(Single(OutboxState.Refused).Error!);
        Biz.Trouble = null;

        // the right comes back, and the person sends it again
        await Outbox.RetryAsync(Outbox.Entries()[0].Id);
        Assert.Empty(Outbox.Entries());
        Assert.Single(Documents.All);

        Biz.Rights = [.. SampleCompany.Me().Rights.Where(right => right != "sales.quotes.write")];
        await Session.RefreshAsync();
        await GoOfflineAsync();
        Assert.False(SyncService.CanSaveDraft(DocumentKinds.Quote));
        await Assert.ThrowsAsync<BusinessException>(() => NewAsync("Kabel"));
        Assert.Empty(Outbox.Entries());
    }

    [Fact]
    public async Task A_right_that_is_gone_does_not_end_the_question_about_a_sent_draft()
    {
        await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        Biz.GoOnline();
        Biz.FailNextAfterProcessing();
        await SyncService.SyncNowAsync();
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.NotFound, Quotes, "module_off");
        await SyncService.SyncNowAsync();
        Assert.NotEmpty(Single(OutboxState.Sent).Error!); // it may well be there
        Biz.Trouble = null;
        await SyncService.SyncNowAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Single(Documents.All);
    }

    [Fact]
    public async Task Disconnecting_deletes_what_waits_only_after_a_yes()
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        Assert.Equal((1, false), Outbox.CountOf(connection.Id));
        await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.DisconnectAsync(connection.Id, onlyHere: true));
        Assert.Single(ConnectionService.List());
        Single(OutboxState.Pending);
        Assert.True(await ConnectionService.DisconnectAsync(connection.Id, onlyHere: true, discardsDrafts: true));
        Assert.False(Directory.Exists(Path.GetDirectoryName(FileOf(connection.Id))));
        Assert.Equal(0, Outbox.CountAll());
    }

    [Fact]
    public async Task Another_account_takes_a_connection_with_waiting_drafts_only_after_a_yes()
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        Biz.GoOnline();
        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.ServiceUnavailable, "POST sales"); // it goes on waiting
        Biz.Account = "bernd@klangwerk.example";
        var asked = new List<int>();
        var keys = Biz.ValidKeys;
        Assert.Contains("bisherigen Konto", (await Assert.ThrowsAsync<BusinessException>(() => ReconnectAsync(count =>
        {
            asked.Add(count);
            return Task.FromResult(false);
        }))).Message);
        Assert.Equal([1], asked);
        Assert.Equal(keys, Biz.ValidKeys); // the new key was given back
        Assert.Equal("anna@klangwerk.example", ConnectionService.Find(connection.Id)!.AccountName);
        Assert.Equal(1, Outbox.CountOf(connection.Id).Count);

        Assert.NotNull(await ReconnectAsync(_ => Task.FromResult(true)));
        Assert.Equal("bernd@klangwerk.example", ConnectionService.Find(connection.Id)!.AccountName);
        Assert.Equal(0, Outbox.CountOf(connection.Id).Count);
        Biz.Trouble = null;
        await SyncService.SyncNowAsync();
        Assert.Empty(Documents.All); // nothing of the one account goes under the name of the other

        Task<Connection?> ReconnectAsync(Func<int, Task<bool>> may) =>
            ConnectionService.ReconnectAsync(connection.Id, Server, _ => { }, new Report<MatDesktop.MatDeviceStart>(_ => Biz.Approve()), may);
    }

    [Fact]
    public async Task The_same_account_signed_in_again_goes_on_with_what_waits()
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        Biz.RemoveDevice();
        Biz.GoOnline();
        await SyncService.SyncNowAsync();
        Assert.Equal(SyncState.Lost, SyncService.Status.State);
        Assert.False(SyncService.CanSaveDraft(DocumentKinds.Quote));
        Assert.Equal(1, Outbox.CountOf(connection.Id).Count);
        await SignIn(connection.Id); // no question: nothing is lost
        await SyncService.SyncNowAsync();
        Assert.Equal(0, Outbox.CountOf(connection.Id).Count);
        Assert.Single(Documents.All);
    }

    // ---------------------------------------------------------------------------------------------------------------- the file

    [Fact]
    public async Task A_damaged_file_is_set_aside_and_a_newer_one_left_alone()
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        await SyncService.StopAsync();
        var path = FileOf(connection.Id);
        Database.Close();
        var good = await File.ReadAllBytesAsync(path);
        await File.WriteAllTextAsync(path, "this is no database, and it is long enough to be taken for one by nobody at all ................................");
        await Restart();
        Assert.Empty(Outbox.Entries());
        Assert.NotNull(Outbox.Trouble); // told, with the way to the folder
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.aside-*"));
        await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.DisconnectAsync(connection.Id, onlyHere: true)); // there may be drafts in it
        await NewAsync("Danach"); // and the work goes on
        Assert.Equal(1, Outbox.Count);

        await File.WriteAllBytesAsync(path, good);
        using (var file = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            file.Open();
            using var command = file.CreateCommand();
            command.CommandText = "UPDATE State SET Value = '99' WHERE Key = 'schema'";
            command.ExecuteNonQuery();
        }

        await Restart();
        Assert.Empty(Outbox.Entries());
        Assert.Contains("neueren", Outbox.Trouble);
        Assert.False(SyncService.CanSaveDraft(DocumentKinds.Quote)); // it could not be stored
        await Assert.ThrowsAsync<BusinessException>(() => NewAsync("Nein"));
        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData("account")]
    [InlineData("server")]
    public async Task A_file_of_another_account_or_server_is_not_sent(string key)
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        await SyncService.StopAsync();
        var path = FileOf(connection.Id);
        using (var file = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            file.Open();
            using var command = file.CreateCommand();
            command.CommandText = $"UPDATE State SET Value = 'another' WHERE Key = '{key}'";
            command.ExecuteNonQuery();
        }

        Biz.GoOnline();
        await Restart();
        await SyncService.SyncNowAsync();
        Assert.Empty(Outbox.Entries());
        Assert.Empty(Documents.All);
        Assert.NotNull(Outbox.Trouble); // set aside, not thrown away
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.aside-*"));
    }

    [Fact]
    public async Task The_file_holds_no_key()
    {
        var connection = await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        Biz.GoOnline();
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.UnprocessableEntity, Quotes, "nobody_knows");
        await SyncService.SyncNowAsync(); // the words of the server name the key: they are not what is kept
        Single(OutboxState.Refused);
        var bytes = await File.ReadAllBytesAsync(FileOf(connection.Id));
        Assert.DoesNotContain(FakeMatBiz.Key, System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------------------------------------------------- what never waits

    [Fact]
    public async Task Issuing_confirming_converting_and_booking_are_never_queued()
    {
        Documents.AddSample();
        Biz.Records().AddSample();
        await Open();
        var (invoice, order, quote) = (SampleCompany.IdOf(SampleCompany.DraftInvoice), SampleCompany.IdOf(SampleCompany.OpenOrder), SampleCompany.IdOf(SampleCompany.SentQuote));
        await GoOfflineAsync();
        var waiting = await NewAsync("Boxen", DocumentKinds.Invoice);
        var entry = Single(OutboxState.Pending);
        await Refused(() => DocumentService.IssueAsync(DocumentKinds.Invoice, invoice, 1, new WriteAttempt()));
        await Refused(() => DocumentService.IssueAsync(DocumentKinds.Invoice, waiting.Id, waiting.Revision, new WriteAttempt()));
        await Refused(() => DocumentService.RunAsync(DocumentKinds.Order, order, Contracts.Sales.OrderActions.Confirm, 1, null, new WriteAttempt()));
        await Refused(() => DocumentService.CancelAsync(DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.LatestInvoice), "Doppelt", 1, new WriteAttempt()));
        await Refused(() => DocumentService.ConvertAsync(DocumentKinds.Quote, quote, DocumentKinds.Order, null, new WriteAttempt()));
        await Refused(() => DocumentService.CreditAsync(DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.LatestInvoice), null, new WriteAttempt()));
        await Refused(() => DocumentService.DeleteDraftAsync(DocumentKinds.Invoice, invoice, 1, new WriteAttempt()));
        await Refused(() => DocumentService.SaveDraftAsync(DocumentKinds.PurchaseOrder, null, Input("Einkauf"), 0, new WriteAttempt()));
        await Refused(() => DocumentService.SaveDraftAsync(DocumentKinds.CreditNote, null, Input("Gutschrift"), 0, new WriteAttempt()));
        await Refused(() => ContactService.SaveAsync(null, ContactService.New(ContactKind.Company) with { Name = "Neu" }, 0, new WriteAttempt()));
        await Refused(() => DocumentService.PdfAsync(waiting.Id));
        Assert.Equal(entry, Single(OutboxState.Pending));

        // and while the server is there again but the draft is not
        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.ServiceUnavailable, "POST invoicing/invoices");
        Biz.GoOnline();
        await SyncService.SyncNowAsync();
        Biz.Trouble = null;
        Assert.True(SyncService.CanWrite);
        Assert.Equal(Outbox.NotThereYet, (await Refused(() => DocumentService.IssueAsync(DocumentKinds.Invoice, waiting.Id, waiting.Revision, new WriteAttempt()))).Message);

        static async Task<BusinessException> Refused(Func<Task> action) => await Assert.ThrowsAnyAsync<BusinessException>(action);
    }

    [Fact]
    public async Task With_the_switch_off_nothing_waits_and_what_waits_already_still_goes()
    {
        await Open();
        await GoOfflineAsync();
        await NewAsync("Boxen");
        SettingsService.Update(settings => settings with { AllowOfflineDrafts = false });
        Assert.False(SyncService.CanSaveDraft(DocumentKinds.Quote));
        await Assert.ThrowsAsync<BusinessException>(() => NewAsync("Kabel"));
        Assert.Equal("Boxen", Assert.Single(DocumentService.List(DocumentKinds.QuotesKey)).Subject);
        await GoOnlineAsync();
        Assert.Equal("Boxen", Assert.Single(Documents.All).Subject);
        Biz.LostAnswers = 2;
        await Assert.ThrowsAsync<BusinessException>(() => NewAsync("Kabel")); // as before this package: the form keeps it
        Assert.Empty(Outbox.Entries());
    }

    [Fact]
    public async Task A_draft_that_is_only_here_is_deleted_without_the_server()
    {
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Boxen");
        Assert.Null(await DocumentService.DeleteDraftAsync(DocumentKinds.Quote, draft.Id, draft.Revision, new WriteAttempt()));
        Assert.Empty(Outbox.Entries());
        Assert.Empty(DocumentService.List(DocumentKinds.QuotesKey));
        await GoOnlineAsync();
        Assert.Empty(Documents.All);
    }

    // ---------------------------------------------------------------------------------------------------------------- a new one without the server

    [Fact]
    public async Task A_new_document_starts_with_what_the_server_said_last()
    {
        Biz.Records().AddSample();
        Lookups.Start();
        await Open();
        await Until(() => Lookups.NewDocument(DocumentKinds.Quote) is not null && Lookups.PaymentTerms is not null);
        await SyncService.SyncNowAsync(); // the cache keeps it
        await GoOfflineAsync();
        await Restart();
        AppClock.Pin(AppClock.Now.AddDays(3));
        var blank = await DocumentService.NewAsync(DocumentKinds.Quote);
        Assert.Equal((new DateOnly(2026, 12, 17), new DateOnly(2027, 1, 16), "vielen Dank für dein Vertrauen."), (blank.DocumentDate, blank.ValidUntil, blank.IntroText));

        var contact = Biz.Records().Contacts.First(known => known.IsCustomer && known.PaymentTermDays is not null);
        await Until(() => ContactService.Find(contact.Id) is not null); // the cache opens in the background
        var its = await DocumentService.NewAsync(DocumentKinds.Invoice, contact.Id);
        Assert.Equal(((Guid?)contact.Id, contact.Name, contact.PaymentTermDays), (its.ContactId, its.Contact?.Name, (int?)its.PaymentTermDays));
        Assert.Equal((contact.Street, contact.City), (its.BillingAddress?.Street, its.BillingAddress?.City));
        Assert.NotEmpty((await DocumentService.PaymentTermsAsync()).Value!);
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.NewAsync(DocumentKinds.Quote, copyOf: Guid.NewGuid())); // a copy needs the server
        await Assert.ThrowsAsync<BusinessException>(() => DocumentService.NewAsync(DocumentKinds.PurchaseOrder));

        // what the contact brings here is what the server says, but for what only it knows
        await GoOnlineAsync();
        var said = await DocumentService.NewAsync(DocumentKinds.Invoice, contact.Id);
        Assert.Equal((said.PaymentTermDays, said.CashDiscountPercent, said.CashDiscountDays), (its.PaymentTermDays, its.CashDiscountPercent, its.CashDiscountDays));
        Assert.Equal(said.Contact?.VatId, its.Contact?.VatId);
        Assert.Equal(said.BillingAddress?.PostalCode, its.BillingAddress?.PostalCode);
    }

    [Fact]
    public async Task Without_a_word_of_the_server_a_new_document_says_so()
    {
        await Open();
        await GoOfflineAsync();
        Assert.Contains("einmal den Server", (await Assert.ThrowsAsync<BusinessException>(() => DocumentService.NewAsync(DocumentKinds.Quote))).Message);
    }

    [Fact]
    public async Task Two_pages_with_the_same_waiting_draft_do_not_overwrite_each_other()
    {
        await Open();
        await GoOfflineAsync();
        var draft = await NewAsync("Eins");
        await ChangeAsync(draft, input => input with { Subject = "Zwei" });
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => ChangeAsync(draft, input => input with { Subject = "Drei" })); // it still shows "Eins"
        Assert.Equal("Zwei", Assert.IsType<DocumentDto>(conflict.Current).Subject);
        Assert.Equal("Zwei", DocumentService.RowOf(draft.Id)!.Subject);
    }

    [Fact]
    public async Task They_go_in_the_order_they_were_made()
    {
        await Open();
        await GoOfflineAsync();
        foreach (var subject in new[] { "Eins", "Zwei", "Drei" })
        {
            await NewAsync(subject); // the clock stands still
        }

        await Restart();
        await GoOnlineAsync();
        Assert.Equal(["Eins", "Zwei", "Drei"], Documents.All.OrderBy(document => document.Number, StringComparer.Ordinal).Select(document => document.Subject));
    }
}
