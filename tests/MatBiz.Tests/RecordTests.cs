using System.Net;
using System.Text.Json;
using MatBiz.Contracts.Client;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Tests;

/// <summary>Changing records: at the server or not at all, once however often it is sent, and never over the change of somebody else.</summary>
public sealed class RecordTests : SyncWorld
{
    private const string Post = "POST " + FakeNotes.List;
    private const string MaybeSaved = "Vielleicht ist es schon gespeichert, versuch es noch einmal.";
    private const string StillWorking = "Der Server arbeitet noch daran, versuch es gleich noch einmal.";

    [Fact]
    public async Task What_is_written_is_in_the_cache_at_once_and_comes_back_as_the_server_has_it()
    {
        await Open();
        var changes = 0;
        void Note(object? sender, CacheChangedEventArgs e) => changes += e.Affects<NoteDto>() ? 1 : 0;
        Cache.Changed += Note;
        var held = Biz.HoldCall("GET changes"); // the stream has no part in it
        var note = await Records.CreateAsync<NoteDto>(FakeNotes.Input("Neu", "Text"), new WriteAttempt());
        Assert.Equal((1, "Neu", "Text"), (note.Revision, note.Title, note.Text));
        Assert.Equal(note, Assert.Single(Cache.All<NoteDto>()));
        var saved = await Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Geändert"), note.Revision, new WriteAttempt());
        Assert.Equal((2, "Geändert"), (saved.Revision, Cache.Find<NoteDto>(note.Id)!.Title));
        var finished = await Records.ActionAsync<NoteDto>(note.Id, "finish", new WriteAttempt());
        Assert.True(finished.IsDone && Cache.Find<NoteDto>(note.Id)!.IsDone);
        await Records.DeleteAsync<NoteDto>(note.Id, finished.Revision, new WriteAttempt());
        Assert.Empty(Cache.All<NoteDto>());
        Assert.Equal(4, changes);
        held.SetResult();
        Assert.True(await SyncService.SyncNowAsync());
        Cache.Changed -= Note;
        Assert.Empty(Cache.All<NoteDto>()); // the stream names it once more, and it stays away
        Assert.Empty(Notes.All);

        // what the server got: an id of this computer, the revision that was seen, a key of its own for each thing
        var calls = Biz.Calls.Where(call => call.IdempotencyKey is not null).ToList();
        Assert.Equal([Post, $"PUT {FakeNotes.List}/{note.Id:D}", $"POST {FakeNotes.List}/{note.Id:D}/actions/finish", $"DELETE {FakeNotes.List}/{note.Id:D}"], calls.Select(call => call.Name));
        Assert.Equal(4, calls.Select(call => call.IdempotencyKey).Distinct().Count());
        Assert.All(calls, call => Assert.True(Guid.TryParse(call.IdempotencyKey, out _)));
        Assert.Contains($"\"id\":\"{note.Id:D}\"", calls[0].Body);
        Assert.Contains("\"revision\":1", calls[1].Body);
        Assert.Contains("\"revision\":3", calls[3].Body);
    }

    [Fact]
    public async Task A_change_of_ones_own_is_synced_at_once()
    {
        await Open();
        await Until(() => Pauses.Count == 1);
        var calls = Biz.CallsOf("GET changes").Count;
        await Records.CreateAsync<NoteDto>(FakeNotes.Input("Neu"), new WriteAttempt());
        await Until(() => Biz.CallsOf("GET changes").Count == calls + 1); // not after ten seconds
    }

    [Fact]
    public async Task A_save_with_an_old_revision_is_a_conflict_and_the_cache_takes_the_current_record()
    {
        var note = Notes.AddOnServer("Anfang");
        await Open();
        var theirs = Notes.ChangeOnServer(note.Id, old => old with { Title = "Von jemand anderem" });
        var held = Biz.HoldCall("GET changes");
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Von mir"), note.Revision, new WriteAttempt()));
        Assert.Equal("Dieser Datensatz wurde inzwischen geändert.", conflict.Message);
        Assert.Equal(theirs, conflict.Current);
        Assert.Equal(theirs, Cache.Find<NoteDto>(note.Id)); // before the stream brings it
        Assert.Equal(theirs, Notes.Find(note.Id)); // nothing was overwritten
        held.SetResult();
        await Assert.ThrowsAsync<ConflictException>(() => Records.DeleteAsync<NoteDto>(note.Id, note.Revision, new WriteAttempt()));
        Assert.NotNull(Notes.Find(note.Id));
        Assert.Equal("Von mir", (await Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Von mir"), theirs.Revision, new WriteAttempt())).Title); // after "Neu laden"
    }

    [Fact]
    public async Task A_retry_after_a_timeout_sends_the_same_idempotency_key()
    {
        await Open();
        Biz.LostAnswers = 1; // the server did it, the answer never came
        var note = await Records.CreateAsync<NoteDto>(FakeNotes.Input("Einmal"), new WriteAttempt());
        var calls = Biz.CallsOf(Post);
        Assert.Equal(2, calls.Count);
        Assert.Equal((calls[0].IdempotencyKey, calls[0].Body), (calls[1].IdempotencyKey, calls[1].Body));
        Assert.Equal(note, Assert.Single(Notes.All));

        Biz.LostAnswers = 1;
        var saved = await Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Einmal geändert"), note.Revision, new WriteAttempt());
        Assert.Equal(2, saved.Revision); // no conflict with the change of one's own
        Biz.LostAnswers = 1;
        await Records.DeleteAsync<NoteDto>(note.Id, saved.Revision, new WriteAttempt());
        Assert.Empty(Notes.All);
        Assert.DoesNotContain(SyncState.Offline, States);
    }

    [Fact]
    public async Task Pressing_save_again_after_no_answer_saves_once()
    {
        await Open();
        var attempt = new WriteAttempt(); // the form keeps it
        Biz.LostAnswers = 2;
        var error = await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Einmal"), attempt));
        Assert.Equal("Der Server hat nicht geantwortet, versuch es noch einmal.", error.Message);
        var note = await Records.CreateAsync<NoteDto>(FakeNotes.Input("Einmal"), attempt);
        Assert.Single(Biz.CallsOf(Post).Select(call => call.IdempotencyKey).Distinct());
        Assert.Equal(note, Assert.Single(Notes.All));

        // the next thing with the same form is another one
        var second = await Records.CreateAsync<NoteDto>(FakeNotes.Input("Einmal"), attempt);
        Assert.NotEqual(note.Id, second.Id);
        Assert.Equal(2, Notes.All.Count);
    }

    [Fact]
    public async Task Other_words_after_no_answer_are_never_taken_for_saved()
    {
        await Open();
        var attempt = new WriteAttempt();
        Biz.LostAnswers = 2;
        await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Erster Text"), attempt));

        // the first try did arrive: a second post would answer with its record and lose the new words without a sound
        for (var press = 0; press < 2; press++)
        {
            var conflict = await Assert.ThrowsAsync<ConflictException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Besserer Text"), attempt));
            Assert.Equal("Erster Text", ((NoteDto)conflict.Current!).Title);
        }

        var there = Assert.Single(Notes.All);
        Assert.Equal("Besserer Text", (await Records.SaveAsync<NoteDto>(there.Id, FakeNotes.Input("Besserer Text"), there.Revision, attempt)).Title);

        // and when it did not arrive, the new words are simply created
        attempt = new WriteAttempt();
        Biz.Trouble = HttpStatusCode.GatewayTimeout;
        Biz.TroubleOnly = Post;
        await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Zweiter Text"), attempt));
        Biz.Trouble = null;
        Assert.Equal("Dritter Text", (await Records.CreateAsync<NoteDto>(FakeNotes.Input("Dritter Text"), attempt)).Title);
        Assert.Equal(["Besserer Text", "Dritter Text"], Notes.All.Select(note => note.Title).Order());
    }

    [Fact]
    public async Task A_form_of_one_company_never_writes_into_another()
    {
        var (saved, deleted, untouched) = (Notes.AddOnServer("Eins"), Notes.AddOnServer("Zwei"), Notes.AddOnServer("Drei"));
        var connection = await Open();
        var (never, lost, save, delete, finish) = (new WriteAttempt(), new WriteAttempt(), new WriteAttempt(), new WriteAttempt(), new WriteAttempt());
        Func<Task>[] forms =
        [
            () => Records.CreateAsync<NoteDto>(FakeNotes.Input("Nie gesendet"), never),
            () => Records.CreateAsync<NoteDto>(FakeNotes.Input("Ohne Antwort"), lost),
            () => Records.SaveAsync<NoteDto>(saved.Id, FakeNotes.Input("Eins, geändert"), saved.Revision, save),
            () => Records.DeleteAsync<NoteDto>(deleted.Id, deleted.Revision, delete),
            () => Records.ActionAsync<NoteDto>(untouched.Id, "finish", finish),
        ];
        foreach (var form in forms[1..4])
        {
            Biz.LostAnswers = 2;
            await Assert.ThrowsAsync<BusinessException>(form);
        }

        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        Assert.True(await SyncService.SyncNowAsync());
        var there = Biz.Notes(SampleCompany.OtherId).AddOnServer("Alpenklang");
        var calls = Biz.Calls.Count(call => call.IdempotencyKey is not null);
        foreach (var form in forms)
        {
            Assert.Equal("Das gehört zu einer anderen Firma, wechsle zuerst dorthin.", (await Assert.ThrowsAsync<BusinessException>(form)).Message);
        }

        Assert.Equal(calls, Biz.Calls.Count(call => call.IdempotencyKey is not null)); // before any call
        Assert.Equal([there], Biz.Notes(SampleCompany.OtherId).All);

        // back in the company, also with a new key, the forms go on: each thing is there once
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await SignIn(connection.Id);
        Assert.True(await SyncService.SyncNowAsync());
        foreach (var form in forms.Where((_, at) => at != 2))
        {
            await form();
        }

        // a new key: the server does not know the save any more whose answer got lost, and the revision keeps it from being done twice
        await Assert.ThrowsAsync<ConflictException>(forms[2]);
        Assert.Equal(["Drei", "Eins, geändert", "Nie gesendet", "Ohne Antwort"], Notes.All.Select(note => note.Title).Order());
        Assert.Equal(["Drei", "Eins, geändert", "Nie gesendet", "Ohne Antwort"], Titles());
        Assert.True(Notes.Find(untouched.Id)!.IsDone);
    }

    [Fact]
    public async Task A_record_the_server_locks_instead_of_deleting_stays()
    {
        var (note, gone) = (Notes.AddOnServer("Mit Rechnung"), Notes.AddOnServer("Weg"));
        Notes.Retained.Add(note.Id);
        await Open();
        var held = Biz.HoldCall("GET changes"); // the stream has no part in it
        var locked = await Records.DeleteAsync<NoteDto>(note.Id, note.Revision, new WriteAttempt());
        Assert.Equal((2, true), (locked!.Revision, locked.IsLocked)); // the page can say so
        Assert.Equal(locked, Cache.Find<NoteDto>(note.Id));

        // once more: nothing changes at the server, so the stream never names the record again
        Assert.Equal(locked, await Records.DeleteAsync<NoteDto>(note.Id, locked.Revision, new WriteAttempt()));
        Assert.Equal(locked, Cache.Find<NoteDto>(note.Id));
        held.SetResult();
        Assert.True(await SyncService.SyncNowAsync());
        await Restart();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(locked, Cache.Find<NoteDto>(note.Id));

        // nobody can say what became of it: it stays until the stream names it
        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.InternalServerError, "GET " + FakeNotes.List);
        held = Biz.HoldCall("GET changes");
        Assert.Null(await Records.DeleteAsync<NoteDto>(gone.Id, gone.Revision, new WriteAttempt()));
        Assert.NotNull(Cache.Find<NoteDto>(gone.Id));
        held.SetResult();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal([locked], Cache.All<NoteDto>());
    }

    [Fact]
    public async Task The_same_words_are_looked_at_again_after_a_refusal()
    {
        var note = Notes.AddOnServer("Alt");
        await Open();
        var attempt = new WriteAttempt();
        Notes.Refusal = "still_linked";
        await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Neu"), note.Revision, attempt));
        Notes.Refusal = null; // the link went in another window
        var saved = await Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Neu"), note.Revision, attempt);
        Assert.Equal((2, "Neu"), (saved.Revision, saved.Title));

        // nobody heard the no: what comes later is not that old one
        Notes.Refusal = "still_linked";
        Biz.LostAnswers = 2;
        await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Neuer"), saved.Revision, attempt));
        Notes.Refusal = null;
        Assert.Equal("Neuer", (await Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Neuer"), saved.Revision, attempt)).Title);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)] // nobody heard of the conflict
    public async Task A_record_deleted_after_a_conflict_stays_away(int lostAnswers)
    {
        var note = Notes.AddOnServer("Anfang");
        await Open();
        Notes.ChangeOnServer(note.Id, old => old with { Title = "Von jemand anderem" });
        var attempt = new WriteAttempt();
        Biz.LostAnswers = lostAnswers;
        await Assert.ThrowsAnyAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Von mir"), note.Revision, attempt));
        Notes.DeleteOnServer(note.Id);
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Empty(Cache.All<NoteDto>());
        await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Von mir"), note.Revision, attempt)); // not there, and no conflict
        Assert.Empty(Cache.All<NoteDto>());
    }

    [Fact]
    public async Task A_late_answer_never_undoes_what_others_did_since()
    {
        var (deleted, changed) = (Notes.AddOnServer("Eins"), Notes.AddOnServer("Zwei"));
        await Open();
        var (first, second) = (new WriteAttempt(), new WriteAttempt());
        Biz.LostAnswers = 2;
        await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(deleted.Id, FakeNotes.Input("Eins, neu"), deleted.Revision, first));
        Biz.LostAnswers = 2;
        await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(changed.Id, FakeNotes.Input("Zwei, neu"), changed.Revision, second));
        Notes.DeleteOnServer(deleted.Id);
        var theirs = Notes.ChangeOnServer(changed.Id, note => note with { Title = "Zwei, von jemand anderem" });
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal([theirs], Cache.All<NoteDto>());

        Assert.Equal("Eins, neu", (await Records.SaveAsync<NoteDto>(deleted.Id, FakeNotes.Input("Eins, neu"), deleted.Revision, first)).Title); // it was saved, and has gone since
        Assert.Equal(theirs, await Records.SaveAsync<NoteDto>(changed.Id, FakeNotes.Input("Zwei, neu"), changed.Revision, second));
        Assert.Equal([theirs], Cache.All<NoteDto>());
        await Restart();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal([theirs], Cache.All<NoteDto>()); // in the file as well
    }

    [Fact]
    public async Task A_record_the_server_does_not_have_leaves_the_cache()
    {
        var notes = new[] { "Speichern", "Aktion", "Löschen", "Bleibt" }.Select(title => Notes.AddOnServer(title)).ToList();
        await Open();
        foreach (var note in notes[..3])
        {
            Notes.Forget(note.Id); // whatever the cause: the stream does not say it
        }

        await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(notes[0].Id, FakeNotes.Input("Neu"), 1, new WriteAttempt()));
        Assert.Equal(["Aktion", "Bleibt", "Löschen"], Titles());
        await Assert.ThrowsAsync<BusinessException>(() => Records.ActionAsync<NoteDto>(notes[1].Id, "finish", new WriteAttempt()));
        Assert.Equal(["Bleibt", "Löschen"], Titles());
        Assert.Null(await Records.DeleteAsync<NoteDto>(notes[2].Id, 1, new WriteAttempt())); // gone is what the person wanted
        Assert.Equal(["Bleibt"], Titles());

        // an action an older server does not know is a 404 as well, and the record is there
        await Assert.ThrowsAsync<BusinessException>(() => Records.ActionAsync<NoteDto>(notes[3].Id, "of-tomorrow", new WriteAttempt()));
        Assert.Equal(["Bleibt"], Titles());
    }

    [Fact]
    public async Task Nobody_reads_that_nothing_was_saved_when_it_may_be()
    {
        await Open();
        var attempt = new WriteAttempt();
        Biz.LostAnswers = 1;
        BeforeRepeat = Biz.GoOffline; // the server has it, and the network goes away
        Assert.Equal(MaybeSaved, (await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Einmal"), attempt))).Message);
        await Until(() => SyncService.Status.State == SyncState.Offline);
        Assert.Equal(MaybeSaved, (await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Einmal"), attempt))).Message);
        Assert.Equal("Ohne Verbindung zum Server lässt sich nichts speichern.",
            (await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Nie gesendet"), new WriteAttempt()))).Message);

        BeforeRepeat = null;
        Biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        var note = await Records.CreateAsync<NoteDto>(FakeNotes.Input("Einmal"), attempt);
        Assert.Equal(note, Assert.Single(Notes.All));

        foreach (var status in new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError })
        {
            Biz.LostAnswers = 1;
            BeforeRepeat = () => (Biz.Trouble, Biz.TroubleOnly) = (status, "PUT");
            Assert.Equal(MaybeSaved, (await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input($"Mit {status}"), note.Revision, attempt))).Message);
            (BeforeRepeat, Biz.Trouble) = (null, null);
            note = await Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input($"Mit {status}"), note.Revision, attempt);
        }

        Assert.Equal(3, note.Revision); // each change once
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the first words are refused in the end
    public async Task Other_words_wait_while_the_server_works_on_the_first_ones(bool isRefused)
    {
        await Open();
        var attempt = new WriteAttempt();
        (Notes.SlowCalls, Biz.LostAnswers) = (1, 1);
        Assert.Equal(StillWorking, (await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Erster Text"), attempt))).Message);
        Assert.Equal(StillWorking, (await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Besserer Text"), attempt))).Message);
        Notes.Refusal = isRefused ? "still_linked" : null;
        Notes.FinishSlow();
        Notes.Refusal = null;
        if (!isRefused)
        {
            for (var press = 0; press < 2; press++)
            {
                var conflict = await Assert.ThrowsAsync<ConflictException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Besserer Text"), attempt));
                Assert.Equal("Erster Text", ((NoteDto)conflict.Current!).Title);
            }

            Assert.Equal("Erster Text", Assert.Single(Notes.All).Title);
            return;
        }

        Assert.Equal("Besserer Text", (await Records.CreateAsync<NoteDto>(FakeNotes.Input("Besserer Text"), attempt)).Title);
        Assert.Equal("Besserer Text", Assert.Single(Notes.All).Title);
    }

    [Fact]
    public async Task Problem_details_become_a_message_at_the_field()
    {
        var note = Notes.AddOnServer("Alt");
        await Open();
        var rule = await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input(""), note.Revision, new WriteAttempt()));
        Assert.Equal(("title", $"Words of the server about {FakeMatBiz.Key}."), (rule.Field, rule.Message)); // the sentence of the rule is the one of the server
        Assert.Equal([note], Cache.All<NoteDto>());
        Assert.Equal("title", (await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input(""), new WriteAttempt()))).Field);

        // trouble that is not about what the person typed gets words of MatBiz
        async Task<string> Refusal(HttpStatusCode status, string code)
        {
            (Biz.Trouble, Biz.TroubleCode, Biz.TroubleOnly) = (status, code, "PUT");
            var refused = await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Neu"), note.Revision, new WriteAttempt()));
            Assert.Null(refused.Field);
            Biz.Trouble = null;
            return refused.Message;
        }

        var asked = Biz.CallsOf("GET me").Count;
        Assert.Equal("Dafür fehlt dir das Recht.", await Refusal(HttpStatusCode.Forbidden, ApiCodes.Forbidden));
        await Until(() => Biz.CallsOf("GET me").Count == asked + 1); // what the person may do is asked again
        Assert.Equal("Das waren zu viele Anfragen, versuch es gleich noch einmal.", await Refusal(HttpStatusCode.TooManyRequests, ApiCodes.RateLimited));
        Assert.Equal("Der Server hat gerade ein Problem, versuch es später noch einmal.", await Refusal(HttpStatusCode.InternalServerError, "error"));
        Assert.Equal("Der Server hat unerwartet geantwortet, versuch es noch einmal.", await Refusal(HttpStatusCode.MethodNotAllowed, "http_405"));
        Assert.Equal(note, Notes.Find(note.Id));
        Assert.DoesNotContain("Words of the server", string.Concat(Directory.EnumerateFiles(AppPaths.LogDirectory, "*.log").Select(File.ReadAllText)));

        Biz.RemoveDevice();
        Assert.Equal("Dieser Computer ist am Server nicht mehr angemeldet.",
            (await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Neu"), note.Revision, new WriteAttempt()))).Message);
        await Until(() => SyncService.Status.State == SyncState.Lost);
    }

    [Fact]
    public async Task A_server_that_still_works_on_it_is_asked_again_and_a_mixed_up_key_is_reported()
    {
        await Open();
        Notes.StillRunning = 3;
        Assert.Equal("Neu", (await Records.CreateAsync<NoteDto>(FakeNotes.Input("Neu"), new WriteAttempt())).Title);
        Assert.Single(Biz.CallsOf(Post).Select(call => call.IdempotencyKey).Distinct());
        Assert.Equal(4, Biz.CallsOf(Post).Count);

        var attempt = new WriteAttempt();
        Notes.StillRunning = 100;
        Assert.Equal("Der Server arbeitet noch daran, versuch es gleich noch einmal.",
            (await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Langsam"), attempt))).Message);
        Notes.StillRunning = 0;
        Assert.Equal("Langsam", (await Records.CreateAsync<NoteDto>(FakeNotes.Input("Langsam"), attempt)).Title);

        (Biz.Trouble, Biz.TroubleCode, Biz.TroubleOnly) = (HttpStatusCode.UnprocessableEntity, ApiCodes.IdempotencyMismatch, "POST");
        Assert.Equal("Das hat nicht geklappt, versuch es noch einmal.", (await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Geheim"), attempt))).Message);
        var report = Assert.Single(ProblemReports.TakeUnseen());
        Assert.True(report.IsFault && report.Text.Contains(FakeNotes.Type, StringComparison.Ordinal));
        Assert.DoesNotContain("Geheim", report.Text);
        Biz.Trouble = null;
        Assert.Equal("Geheim", (await Records.CreateAsync<NoteDto>(FakeNotes.Input("Geheim"), attempt)).Title);
        var last = Biz.CallsOf(Post).TakeLast(2).ToList();
        Assert.NotEqual(last[0].IdempotencyKey, last[1].IdempotencyKey);
    }

    [Fact]
    public async Task Giving_up_a_change_is_no_lost_connection_and_what_the_server_did_comes_with_the_stream()
    {
        await Open();
        using var leave = new CancellationTokenSource();
        var held = Biz.HoldCall(Post);
        var create = Records.CreateAsync<NoteDto>(FakeNotes.Input("Seite verlassen"), new WriteAttempt(), ct: leave.Token);
        await Until(() => Biz.CallsOf(Post).Count == 1);
        await leave.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => create);
        held.SetResult();
        Assert.Equal(SyncState.Online, SyncService.Status.State);
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Seite verlassen"], Titles());

        // the network goes away in the middle: the person hears it, and the state follows at once
        Biz.GoOffline();
        Assert.Equal("Ohne Verbindung zum Server lässt sich nichts speichern.", (await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Zu spät"), new WriteAttempt()))).Message);
        await Until(() => SyncService.Status.State == SyncState.Offline);
    }

    [Fact]
    public async Task Kinds_that_share_a_dto_are_named()
    {
        await SyncService.StopAsync();
        CacheKinds.Register(FakeNotes.Module, "sample.other", new RecordPaths("sample/others"), NoteJson.Default.NoteDto, note => note.Title, _ => "");
        Notes.AddOnServer("Eins");
        Notes.AddOther("sample.other");
        await Open();
        Assert.Single(Cache.All<NoteDto>(FakeNotes.Type));
        Assert.Single(Cache.All<NoteDto>("sample.other"));
        Assert.Equal((2, 2), (Cache.All<NoteDto>().Count, Cache.Count<NoteDto>()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Wohin?"), new WriteAttempt()));
        Assert.Equal("Dorthin", (await Records.CreateAsync<NoteDto>(FakeNotes.Input("Dorthin"), new WriteAttempt(), type: FakeNotes.Type)).Title);
        Assert.Throws<InvalidOperationException>(() => CacheKinds.Register(FakeNotes.Module, "sample.late", new RecordPaths("x"), NoteJson.Default.NoteDto, note => note.Title, _ => "")); // a cache is open
    }

    [Fact]
    public void An_input_keeps_its_fields_and_gets_the_id_and_the_revision_of_the_call()
    {
        var id = Guid.NewGuid();
        var body = JsonDocument.Parse(RecordInput.Body(FakeNotes.Input("Titel"), id, 7)).RootElement;
        Assert.Equal(("Titel", id, 7), (body.GetProperty("title").GetString(), body.GetProperty("id").GetGuid(), body.GetProperty("revision").GetInt32()));
        Assert.Equal("{}", RecordInput.Body(null, null, null));
    }
}
