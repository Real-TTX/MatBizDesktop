using System.Net;
using System.Text;
using MatBiz.Contracts.Client;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using Microsoft.Data.Sqlite;

namespace MatBiz.Tests;

/// <summary>The cache of a company and the sync that fills it: what arrives, what survives, what never mixes, and what happens while the server is away.</summary>
public sealed class SyncTests : SyncWorld
{
    [Fact]
    public async Task The_first_sync_fills_the_cache_page_by_page()
    {
        Biz.PageSize = 2;
        foreach (var title in new[] { "Eins", "Zwei", "Drei", "Vier", "Fünf" })
        {
            Notes.AddOnServer(title);
        }

        await SignIn();
        var held = Biz.HoldCall("GET changes");
        SyncService.Start();
        Assert.Equal((SyncState.Syncing, "biz.example.com", null, false), (SyncService.Status.State, SyncService.Status.Host, SyncService.Status.LastSync, SyncService.CanWrite)); // nobody answered yet
        Assert.Empty(Cache.All<NoteDto>());
        held.SetResult();
        Assert.True(await SyncService.SyncNowAsync());

        Assert.Equal(5, Cache.Count<NoteDto>());
        Assert.Equal(["Drei", "Eins", "Fünf", "Vier", "Zwei"], Titles());
        Assert.Equal((SyncState.Online, true), (SyncService.Status.State, SyncService.CanWrite));
        Assert.NotNull(SyncService.Status.LastSync);
        var first = Biz.CallsOf("GET changes").Take(3).ToList();
        Assert.Equal("", first[0].Query);
        Assert.All(first.Skip(1), call => Assert.StartsWith("?since=", call.Query));
        Assert.All(first, call => Assert.Equal((FakeMatBiz.Key, SampleCompany.Id.ToString("D")), (call.Key, call.Company)));
        Assert.Equal([SyncState.Syncing, SyncState.Online], States);
    }

    [Fact]
    public async Task The_cursor_survives_a_restart_and_nothing_is_fetched_twice()
    {
        var note = Notes.AddOnServer("Vor dem Neustart");
        await Open();
        var last = SyncService.Status.LastSync;
        await SyncService.StopAsync();
        var calls = Biz.CallsOf("GET changes").Count;

        // the program starts without the server: what is here can be read at once, with the rights of the last answer
        Biz.GoOffline();
        await Restart();
        await Until(() => SyncService.Status.State == SyncState.Offline);
        Assert.Equal(note, Cache.Find<NoteDto>(note.Id));
        Assert.True(Session.HasModule("sample") && Session.IsDue);
        Assert.Equal(last, SyncService.Status.LastSync);

        Biz.GoOnline();
        var changes = new List<CacheChangedEventArgs>();
        void Note(object? sender, CacheChangedEventArgs e) => changes.Add(e);
        Cache.Changed += Note;
        Assert.True(await SyncService.SyncNowAsync());
        Cache.Changed -= Note;
        Assert.All(Biz.CallsOf("GET changes").Skip(calls), call => Assert.StartsWith("?since=", call.Query)); // never from the beginning again
        Assert.Empty(changes); // and nothing came a second time
        Assert.Equal(["Vor dem Neustart"], Titles());
        Assert.False(Session.IsDue); // who is signed in was asked again as well
    }

    [Fact]
    public async Task A_change_on_the_server_arrives_and_a_deleted_record_leaves()
    {
        var (first, second) = (Notes.AddOnServer("Eins"), Notes.AddOnServer("Zwei"));
        await Open();
        var changes = new List<CacheChangedEventArgs>();
        void Note(object? sender, CacheChangedEventArgs e) => changes.Add(e);
        Cache.Changed += Note;
        Notes.ChangeOnServer(first.Id, note => note with { Title = "Eins, geändert" });
        Notes.DeleteOnServer(second.Id);
        await Until(() => Pauses.Count > 0);
        EndPause(); // by itself, after ten seconds
        await Until(() => changes.Count > 0);
        Cache.Changed -= Note;
        Assert.Equal(TimeSpan.FromSeconds(10), Pauses[0]);
        Assert.Equal(["Eins, geändert"], Titles());
        Assert.Null(Cache.Find<NoteDto>(second.Id));
        var change = Assert.Single(changes);
        Assert.True(change.Affects<NoteDto>() && !change.IsEverything);
    }

    [Theory]
    [InlineData(1, 3)] // the server allows 600 calls a minute
    [InlineData(30, 30)]
    public async Task The_time_between_two_syncs_is_a_setting(int seconds, int expected)
    {
        SettingsService.Update(settings => settings with { SyncIntervalSeconds = seconds });
        await Open();
        await Until(() => Pauses.Count == 1);
        Assert.Equal(TimeSpan.FromSeconds(expected), Pauses[0]);
    }

    [Fact]
    public async Task A_full_answer_replaces_the_cache()
    {
        var note = Notes.AddOnServer("Alt");
        Notes.ChangeOnServer(note.Id, old => old);
        Notes.AddOnServer("Weg");
        await Open();
        Assert.Equal(2, Cache.Find<NoteDto>(note.Id)!.Revision);

        // the server was set up again from an older backup: the cursor is no good, the same record has an older revision
        Notes.StartAgain(note with { Title = "Aus der Sicherung" });
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Aus der Sicherung"], Titles());
        Assert.Equal(1, Cache.Find<NoteDto>(note.Id)!.Revision);
    }

    [Fact]
    public async Task An_entry_without_a_record_is_fetched_from_its_module()
    {
        Notes.NamesOnly = true;
        var (first, gone, broken) = (Notes.AddOnServer("Eins"), Notes.AddOnServer("Gleich weg"), Notes.AddOnServer("Kaputt"));
        Biz.TroubleOnly = $"GET {FakeNotes.List}/{broken.Id:D}";
        Biz.Trouble = HttpStatusCode.InternalServerError;
        var other = Notes.AddOther("sample.empty"); // a kind this client does not know: only the reference stays
        await SignIn();
        var held = Biz.HoldCall("GET changes");
        SyncService.Start();
        await Until(() => Biz.CallsOf("GET changes").Count == 1);
        Notes.DeleteOnServer(gone.Id);
        held.SetResult();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal([first], Cache.All<NoteDto>());
        Assert.Equal(SyncState.Online, SyncService.Status.State); // one record the server cannot give stops nothing
        Assert.DoesNotContain(Biz.Calls, call => call.Name.Contains(other.ToString("D"), StringComparison.Ordinal));
        await SyncService.SyncNowAsync();
        Assert.Single(Biz.CallsOf($"GET {FakeNotes.List}/{broken.Id:D}")); // not every ten seconds again

        // the program ended before it had everything: the rest comes after the next start
        Biz.Trouble = null;
        await Restart();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Eins", "Kaputt"], Titles());

        // a change that is only named: the old content stays until the new one is here
        Notes.ChangeOnServer(first.Id, note => note with { Title = "Eins, neu" });
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Eins, neu", "Kaputt"], Titles());
    }

    [Fact]
    public async Task A_record_that_could_not_be_fetched_gets_another_chance()
    {
        AppClock.Pin(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));
        Notes.NamesOnly = true;
        var note = Notes.AddOnServer("Eins");
        await Open();
        Biz.TroubleOnly = "GET " + FakeNotes.List;

        async Task ChangeInTroubleAsync(HttpStatusCode trouble, string title)
        {
            Biz.Trouble = trouble;
            Notes.ChangeOnServer(note.Id, old => old with { Title = title });
            Assert.True(await SyncService.SyncNowAsync());
            Biz.Trouble = null;
            Assert.True(await SyncService.SyncNowAsync());
            Assert.NotEqual([title], Titles()); // not every ten seconds again
        }

        await ChangeInTroubleAsync(HttpStatusCode.Forbidden, "Zwei");
        Notes.ChangeOnServer(note.Id, old => old with { Title = "Drei" });
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Drei"], Titles()); // a newer state is another question

        await ChangeInTroubleAsync(HttpStatusCode.Forbidden, "Vier");
        await SyncService.RebuildAsync();
        Assert.Equal(["Vier"], Titles());

        await ChangeInTroubleAsync(HttpStatusCode.InternalServerError, "Fünf");
        AppClock.Pin(AppClock.UtcNow.AddMinutes(11));
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Fünf"], Titles()); // a fault of the server goes by, without any change of the record
    }

    [Fact]
    public async Task Without_the_server_the_cache_is_readable_and_every_write_is_refused()
    {
        var note = Notes.AddOnServer("Lesbar");
        var connection = await Open();
        Biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        Assert.Equal((SyncState.Offline, false), (SyncService.Status.State, SyncService.CanWrite));
        Assert.Equal([note], Cache.All<NoteDto>());
        Assert.Single(Cache.Search("lesbar"));
        Assert.Equal(ConnectionState.Connected, ConnectionService.Find(connection.Id)!.State); // no lost sign-in: the connection stays open
        Assert.NotNull(Session.Client);

        var calls = Biz.Calls.Count;
        var refused = new[]
        {
            await Assert.ThrowsAsync<BusinessException>(() => Records.CreateAsync<NoteDto>(FakeNotes.Input("Neu"), new WriteAttempt())),
            await Assert.ThrowsAsync<BusinessException>(() => Records.SaveAsync<NoteDto>(note.Id, FakeNotes.Input("Neu"), 1, new WriteAttempt())),
            await Assert.ThrowsAsync<BusinessException>(() => Records.ActionAsync<NoteDto>(note.Id, "finish", new WriteAttempt())),
            await Assert.ThrowsAsync<BusinessException>(() => Records.DeleteAsync<NoteDto>(note.Id, 1, new WriteAttempt())),
        };
        Assert.All(refused, error => Assert.Equal("Ohne Verbindung zum Server lässt sich nichts speichern.", error.Message));
        Assert.Equal(calls, Biz.Calls.Count); // before any call
        Assert.Equal([note], Cache.All<NoteDto>());
        Assert.Equal("Ohne Verbindung zum Server lässt sich der Cache nicht neu aufbauen.", (await Assert.ThrowsAsync<BusinessException>(() => SyncService.RebuildAsync())).Message);
        Assert.Equal([note], Cache.All<NoteDto>());
    }

    [Fact]
    public async Task Coming_back_online_catches_up()
    {
        var note = Notes.AddOnServer("Vorher");
        await Open();
        await Until(() => Pauses.Count == 1);
        Biz.GoOffline();
        for (var failure = 1; failure <= 6; failure++)
        {
            Assert.False(await SyncService.SyncNowAsync());
            await Until(() => Pauses.Count == failure + 1);
        }

        Assert.Equal([5, 10, 20, 40, 60, 60], Pauses.Skip(1).Select(pause => (int)pause.TotalSeconds));
        Notes.ChangeOnServer(note.Id, old => old with { Title = "Nachher" });
        Notes.AddOnServer("Neu");
        Biz.GoOnline();
        EndPause(); // nobody has to press anything
        await Until(() => SyncService.Status.State == SyncState.Online);
        Assert.Equal(["Nachher", "Neu"], Titles());
        await Until(() => Pauses.Count == 8);
        Assert.Equal(TimeSpan.FromSeconds(10), Pauses[^1]);
        Assert.Equal([SyncState.Syncing, SyncState.Online, SyncState.Offline, SyncState.Online], States);
    }

    [Fact]
    public async Task Each_connection_and_company_has_its_own_cache_file()
    {
        Notes.AddOnServer("Klangwerk");
        Biz.Notes(SampleCompany.OtherId).AddOnServer("Alpenklang");
        var first = await Open();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        Assert.DoesNotContain("Klangwerk", Titles()); // at once, not when the server has answered
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Alpenklang"], Titles());

        var second = await SignIn(OtherServer);
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Klangwerk"], Titles());
        await SyncService.StopAsync();
        Assert.All([FileOf(first), FileOf(first, SampleCompany.OtherId), FileOf(second)], file => Assert.True(File.Exists(file)));

        // back in the first company without the server: its own cache, its own cursor
        SyncService.Start();
        await ConnectionService.OpenAsync(first.Id);
        Biz.GoOffline();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await Until(() => SyncService.Status.State == SyncState.Offline && Cache.Count<NoteDto>() == 1);
        Assert.Equal((SampleCompany.Name, "Klangwerk"), (Session.Company?.Name, Assert.Single(Titles())));
        Assert.Equal(SampleCompany.Id, ConnectionService.Find(first.Id)!.CompanyId);
    }

    [Fact]
    public async Task Disconnecting_deletes_the_cache()
    {
        Notes.AddOnServer("Geht weg");
        var connection = await Open();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await SyncService.SyncNowAsync();
        var folder = CacheStore.FolderOf(connection.Id);
        Assert.Equal(2, Directory.GetFiles(folder, "*.db").Length);
        Assert.True(await ConnectionService.DisconnectAsync(connection.Id));
        Assert.False(Directory.Exists(folder));
        Assert.Empty(Cache.All<NoteDto>());
        Assert.Equal(SyncState.None, SyncService.Status.State);

        // what a crash left behind goes with the next start
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(FileOf(connection), "left behind");
        await Restart();
        await Until(() => !Directory.Exists(folder));
    }

    [Fact]
    public async Task Another_account_or_server_never_reads_the_old_cache()
    {
        Notes.AddOnServer("Nur für Anna");
        var connection = await Open();
        var file = FileOf(connection);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await SyncService.SyncNowAsync();
        Biz.Account = "ben@klangwerk.example";
        Biz.LastCompany = SampleCompany.OtherId;
        await SignIn(connection.Id);
        Assert.False(File.Exists(file)); // also the company that is not open
        Assert.True(await SyncService.SyncNowAsync());
        await SyncService.StopAsync();

        // even when the file could not be deleted: it says whose it is
        var owner = new CacheOwner(connection.Id, SampleCompany.Id, Guid.NewGuid(), Server);
        using (var anna = CacheStore.Open(owner))
        {
            anna.Apply([new ChangeEntryDto("sample", FakeNotes.Type, Guid.NewGuid(), 1, false, AppClock.UtcNow, null)], "cursor", isFull: true, anna.Ask());
            Assert.Equal((1, "cursor"), (anna.Count, anna.Cursor));
        }

        foreach (var other in new[] { owner with { AccountId = Guid.NewGuid() }, owner with { Server = OtherServer } })
        {
            using (var store = CacheStore.Open(other))
            {
                Assert.Equal((0, (string?)null, false), (store.Count, store.Cursor, store.IsInMemory));
            }

            Assert.Null(CacheStore.ReadMe(owner));
        }
    }

    [Fact]
    public async Task An_unknown_type_is_kept_and_breaks_nothing()
    {
        Notes.AddOther("sample.future");
        Notes.AddOther("kernel.empty");
        Notes.AddOnServer("Bekannt");
        var connection = await Open();
        Assert.Equal(SyncState.Online, SyncService.Status.State);
        Assert.Equal(["Bekannt"], Titles());
        await SyncService.StopAsync();
        using (var store = CacheStore.Open(OwnerOf(connection)))
        {
            Assert.Equal(3, store.Count);
            Assert.Contains("fromTheFuture", Assert.Single(store.All("sample.future")).Json);
        }

        // a later version of MatBiz knows the kind: what is there can be read without asking for it again. What it cannot read stays out of the lists.
        CacheKinds.Reset();
        FakeNotes.Register();
        CacheKinds.Register("sample", "sample.future", new RecordPaths("sample/future"), NoteJson.Default.NoteInput, input => input.Title ?? "Ohne Titel", _ => "");
        await Restart();
        await SyncService.SyncNowAsync();
        Assert.Equal("Ohne Titel", Assert.Single(Cache.Search("ohne")).Title);
        Assert.Equal(["Bekannt"], Titles());
    }

    [Fact]
    public async Task A_cache_of_another_schema_is_rebuilt()
    {
        Notes.AddOnServer("Von vorn");
        var connection = await Open();
        await SyncService.StopAsync();
        var calls = Biz.CallsOf("GET changes").Count;
        Execute(FileOf(connection), "UPDATE State SET Value = '0' WHERE Key = 'schema'; UPDATE Record SET Json = '{\"id\":\"old\"}'");
        await Restart();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Von vorn"], Titles());
        Assert.Contains(Biz.CallsOf("GET changes").Skip(calls), call => call.Query.Length == 0); // asked from the beginning
        await SyncService.StopAsync();
        using var store = CacheStore.Open(OwnerOf(connection));
        Assert.Equal(1, store.Count);
    }

    // ---------------------------------------------------------------------------------------------------------------- what must never happen

    [Fact]
    public void An_older_revision_never_replaces_a_newer_one()
    {
        using var store = CacheStore.Open(new CacheOwner(Guid.NewGuid(), Guid.NewGuid(), null, Server));
        var id = Guid.NewGuid();
        ChangeEntryDto Entry(long revision, bool isDeleted = false) =>
            new("sample", FakeNotes.Type, id, revision, isDeleted, AppClock.UtcNow, isDeleted ? null : System.Text.Json.JsonElement.Parse($$"""{"revision":{{revision}}}"""));
        string? Json() => store.All(FakeNotes.Type).SingleOrDefault()?.Json;

        var before = store.Ask(); // a question that is answered late
        store.Apply([Entry(5)], "a", isFull: false, store.Ask());
        Assert.Empty(store.Apply([Entry(4)], "b", isFull: false, store.Ask()));
        Assert.Empty(store.Apply([Entry(4, isDeleted: true)], "c", isFull: false, store.Ask()));
        Assert.False(store.Take("sample", FakeNotes.Type, id, 3, """{"revision":3}""", isOwnChange: true));
        Assert.Equal("""{"revision":5}""", Json());

        // saved here while a full answer was on its way: the answer does not know it yet
        Assert.True(store.Take("sample", FakeNotes.Type, id, 6, """{"revision":6}""", isOwnChange: true));
        store.Apply([Entry(5)], "d", isFull: true, before);
        Assert.Equal("""{"revision":6}""", Json());

        // deleted here while an answer was on its way: it does not come back
        Assert.True(store.Remove("sample", FakeNotes.Type, id, 6));
        store.Apply([Entry(6)], "e", isFull: false, before);
        store.Apply([Entry(6)], "f", isFull: true, before);
        Assert.False(store.Take("sample", FakeNotes.Type, id, 6, """{"revision":6}""", isOwnChange: false));
        Assert.Null(Json());
        store.Apply([Entry(8)], "g", isFull: false, store.Ask()); // restored at the server
        Assert.Equal("""{"revision":8}""", Json());
        Assert.True(store.Remove("sample", FakeNotes.Type, id, 8));
        store.Apply([Entry(2)], "h", isFull: true, store.Ask()); // the server was set up from a backup of before
        Assert.Equal("""{"revision":2}""", Json());
    }

    [Fact]
    public async Task An_answer_for_the_company_before_never_lands_in_the_cache_of_the_new_one()
    {
        var connection = await Open();
        Notes.AddOnServer("Klangwerk, spät");
        Biz.Notes(SampleCompany.OtherId).AddOnServer("Alpenklang");
        var held = Biz.HoldCall("GET changes");
        var late = SyncService.SyncNowAsync();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        held.SetResult();
        Assert.False(await late);
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Alpenklang"], Titles());

        // a change that is answered after the switch: the server did it, this company's cache does not get it
        var save = Biz.HoldCall($"POST {FakeNotes.List}");
        var created = Records.CreateAsync<NoteDto>(FakeNotes.Input("Noch in Alpenklang"), new WriteAttempt());
        await Until(() => Biz.CallsOf($"POST {FakeNotes.List}").Count == 1);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        Assert.True(await SyncService.SyncNowAsync());
        save.SetResult();
        Assert.Equal("Noch in Alpenklang", (await created).Title);
        Assert.Equal(["Klangwerk, spät"], Titles());
        Assert.DoesNotContain(SyncState.Offline, States); // calls that were given up say nothing about the server

        await SyncService.StopAsync();
        using var other = CacheStore.Open(OwnerOf(connection) with { CompanyId = SampleCompany.OtherId });
        Assert.All(other.All(FakeNotes.Type), record => Assert.Contains("Alpenklang", record.Json));
    }

    [Fact]
    public void The_cursor_is_stored_with_its_records_or_not_at_all()
    {
        var owner = new CacheOwner(Guid.NewGuid(), Guid.NewGuid(), null, Server);
        ChangeEntryDto Entry() => new("sample", FakeNotes.Type, Guid.NewGuid(), 1, false, AppClock.UtcNow, null);
        using (var store = CacheStore.Open(owner))
        {
            store.Apply([Entry()], "first", isFull: true, store.Ask());
        }

        // the program dies between the records and the cursor
        Execute(CacheStore.FileOf(owner.ConnectionId, owner.CompanyId), "CREATE TRIGGER Crash BEFORE UPDATE ON State WHEN NEW.Key = 'cursor' BEGIN SELECT RAISE(ABORT, 'crash'); END");
        using (var store = CacheStore.Open(owner))
        {
            Assert.Throws<CacheStoreException>(() => store.Apply([Entry(), Entry()], "second", isFull: true, store.Ask()));
            Assert.Equal((1, "first"), (store.Count, store.Cursor));
        }
    }

    [Fact]
    public async Task A_damaged_cache_is_filled_again_and_a_locked_one_lives_in_memory()
    {
        Notes.AddOnServer("Wieder da");
        var connection = await Open();
        await SyncService.StopAsync();
        await File.WriteAllBytesAsync(FileOf(connection), Encoding.UTF8.GetBytes(new string('x', 9000)));
        await Restart();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Wieder da"], Titles());
        await SyncService.StopAsync();
        using (var store = CacheStore.Open(OwnerOf(connection)))
        {
            Assert.Equal((1, false), (store.Count, store.IsInMemory));
        }

        // Windows: another program has the file for itself. The sync works all the same, and the next start finds the file as it was.
        using (new FileStream(FileOf(connection), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Notes.AddOnServer("Neu");
            await Restart();
            Assert.True(await SyncService.SyncNowAsync());
            Assert.Equal(["Neu", "Wieder da"], Titles());
            Assert.True(SyncService.CanWrite);
            await SyncService.StopAsync();
        }

        // damaged in the middle of the work: the lists stay, the file is made anew
        await Restart();
        Assert.True(await SyncService.SyncNowAsync());
        Execute(FileOf(connection), "DROP TABLE Record");
        Notes.AddOnServer("Noch eins");
        await SyncService.SyncNowAsync();
        Assert.Equal(["Neu", "Wieder da"], Titles());
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Neu", "Noch eins", "Wieder da"], Titles());
    }

    [Fact]
    public async Task One_record_whose_words_cannot_be_made_costs_only_its_words()
    {
        CacheKinds.Reset();
        CacheKinds.Register(FakeNotes.Module, FakeNotes.Type, new RecordPaths(FakeNotes.List), NoteJson.Default.NoteDto,
            note => note.Title == "Ohne Titel" ? throw new InvalidOperationException("words of the record") : note.Title, note => note.Text!.Trim());
        Notes.AddOnServer("Ohne Titel", "Findbar");
        Notes.AddOnServer("Ohne Text");
        Notes.AddOnServer("Aus einem PDF", "Verbund\uFFFEestrich");
        Notes.AddOnServer("Ohne Text, auch");
        await Open();
        Assert.Equal(["Aus einem PDF", "Ohne Text", "Ohne Text, auch", "Ohne Titel"], Titles());
        await Restart();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Aus einem PDF", "Ohne Text", "Ohne Text, auch", "Ohne Titel"], Titles());
        Assert.Equal(["Ohne Text", "Ohne Text, auch"], Cache.Search("ohne text").Select(hit => hit.Title));
        Assert.Equal("", Assert.Single(Cache.Search("findbar")).Title);
        Assert.Equal("Aus einem PDF", Assert.Single(Cache.Search("verbundestrich")).Title);
        var log = string.Concat(Directory.EnumerateFiles(AppPaths.LogDirectory, "*.log").Select(File.ReadAllText));
        Assert.DoesNotContain("words of the record", log);
        Assert.Equal(2, log.Split(FakeNotes.Type).Length); // it stands there once, not for every record
    }

    [Fact]
    public void Folding_a_text_never_fails()
    {
        foreach (var (text, expected) in new[]
                 {
                     ("Estrich\uFFFE", "estrich"), ("\uD83DMüller", "muller"), ("Müller\uDE00", "muller"), // half a character, which an attribute could not hold
                     ("\uD83D\uDE00 Müller", "\uD83D\uDE00 muller"), ("\uFFFF\uFDD0Ä", "\uFFFF\uFDD0a"), ("\uFFFE", ""), ("", ""),
                 })
        {
            Assert.Equal(expected, CacheKinds.Fold(text));
            Assert.Empty(Cache.Search(text));
        }
    }

    [Fact]
    public async Task A_cache_that_cannot_be_opened_is_tried_again_and_can_be_rebuilt()
    {
        Notes.AddOnServer("Wieder da");
        var connection = await Open();
        await SyncService.StopAsync();
        Execute(FileOf(connection), "INSERT INTO Record VALUES ('sample', 'sample.note', 'no id', 9, '{}', 0, '')"); // nothing a damaged file looks like
        var before = Pauses.Count;
        await Restart();
        await Until(() => Pauses.Count == before + 1);
        Assert.Equal((SyncState.Offline, false, true), (SyncService.Status.State, SyncService.CanWrite, SyncService.Status.CanRebuild));
        EndPause();
        await Until(() => Pauses.Count == before + 2); // it goes on by itself
        Assert.Equal([5, 10], Pauses.Skip(before).Select(pause => (int)pause.TotalSeconds));

        Assert.True(await SyncService.RebuildAsync());
        Assert.Equal((SyncState.Online, true, true), (SyncService.Status.State, SyncService.CanWrite, SyncService.Status.CanRebuild));
        Assert.Equal(["Wieder da"], Titles());
        await Restart();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Wieder da"], Titles());
    }

    [Fact]
    public async Task A_full_answer_that_breaks_off_says_so_and_who_is_signed_in_is_asked_later()
    {
        for (var at = 0; at < 5; at++)
        {
            Notes.AddOnServer($"Notiz {at}");
        }

        await Open();
        Assert.False(SyncService.Status.IsFilling);

        // a module is switched on: everything comes again, and the network goes after the first page
        Biz.PageSize = 2;
        Biz.MoreModules = [FakeNotes.Module, "more"];
        var answers = 0;
        Biz.ChangesInstead = since => ++answers == 1 ? Notes.Changes(since, 2, "sample,more") : throw new HttpRequestException(HttpRequestError.ConnectionError, "away");
        Assert.False(await SyncService.SyncNowAsync());
        Assert.Equal(2, Cache.Count<NoteDto>());
        Assert.Equal((SyncState.Offline, null, true), (SyncService.Status.State, SyncService.Status.LastSync, SyncService.Status.IsFilling));
        await Restart();
        await Until(() => SyncService.Status.State == SyncState.Offline);
        Assert.Equal((null, true), (SyncService.Status.LastSync, SyncService.Status.IsFilling)); // the file knows it, too

        // the rest is no full answer, and all the same the rights are asked for
        Biz.ChangesInstead = null;
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal((5, false), (Cache.Count<NoteDto>(), SyncService.Status.IsFilling));
        Assert.NotNull(SyncService.Status.LastSync);

        async Task SwitchOnAsync(string module, Func<Task> trouble)
        {
            Biz.MoreModules = [FakeNotes.Module, module];
            await trouble();
            Assert.False(Session.HasModule(module));
            (Biz.ChangesInstead, Biz.Trouble) = (null, null);
            Assert.True(await SyncService.SyncNowAsync());
            Assert.True(Session.HasModule(module)); // not in a quarter of an hour
        }

        await SwitchOnAsync("broken-off", async () =>
        {
            answers = 0;
            Biz.ChangesInstead = since => ++answers == 1 ? Notes.Changes(since, 2, "sample,broken-off") : throw new HttpRequestException(HttpRequestError.ConnectionError, "away");
            Assert.False(await SyncService.SyncNowAsync());
        });
        await SwitchOnAsync("me-fails", async () =>
        {
            (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.InternalServerError, "GET me");
            Assert.True(await SyncService.SyncNowAsync());
        });
    }

    [Fact]
    public async Task Rebuilding_a_huge_company_goes_on_and_never_starts_again()
    {
        await Open();
        const int Answers = SyncRun.MostAnswers + 5;
        ChangesDto Page(string? since)
        {
            var at = since is null ? 1 : int.Parse(since) + 1;
            return new ChangesDto($"{at}", HasMore: at < Answers, Full: since is null, []);
        }

        Biz.ChangesInstead = Page;
        Assert.False(await SyncService.RebuildAsync()); // not here yet, and no word of a server that is away
        Assert.Equal((SyncState.Syncing, true), (SyncService.Status.State, SyncService.Status.IsFilling));
        var calls = Biz.CallsOf("GET changes").Count;
        Assert.True(await SyncService.RebuildAsync());
        Assert.Equal(5, Biz.CallsOf("GET changes").Count - calls);
        Assert.False(SyncService.Status.IsFilling);
        Biz.ChangesInstead = _ => new ChangesDto("1", HasMore: false, Full: true, []);
        Assert.True(await SyncService.RebuildAsync());
        Assert.Equal("", Biz.CallsOf("GET changes")[^1].Query); // complete: now it is from the beginning again
    }

    [Fact]
    public async Task An_answer_that_never_ends_does_not_keep_MatBiz_busy()
    {
        var at = 0;
        Biz.ChangesInstead = _ => new ChangesDto($"cursor {++at}", HasMore: true, Full: at == 1, []);
        await SignIn();
        SyncService.Start();
        await Until(() => Pauses.Count == 1);
        Assert.Equal(SyncRun.MostAnswers, at);
        Assert.Equal((SyncState.Syncing, true), (SyncService.Status.State, SyncService.CanWrite)); // not complete, and the server does answer

        // a cursor that stands still
        Biz.ChangesInstead = cursor => new ChangesDto(cursor!, HasMore: true, Full: false, []);
        var calls = Biz.CallsOf("GET changes").Count;
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(calls + 1, Biz.CallsOf("GET changes").Count);

        // a server that takes no cursor and always has more
        Biz.ChangesInstead = _ => new ChangesDto($"cursor {++at}", HasMore: true, Full: true, []);
        calls = Biz.CallsOf("GET changes").Count;
        Assert.False(await SyncService.SyncNowAsync());
        Assert.True(Biz.CallsOf("GET changes").Count - calls <= 4);

        // an answer that is none of MatBiz (the sign-in page of a hotel)
        Biz.ChangesInstead = _ => new ChangesDto(null!, false, false, null!);
        Assert.False(await SyncService.SyncNowAsync());
        Assert.Equal(SyncState.Offline, SyncService.Status.State);
    }

    [Fact]
    public async Task A_server_that_asks_for_patience_gets_it_and_one_that_lost_the_key_ends_the_session()
    {
        Notes.AddOnServer("Bleibt");
        var connection = await Open();
        await Until(() => Pauses.Count == 1);
        (Biz.Trouble, Biz.RetryAfter) = (HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(90));
        Assert.False(await SyncService.SyncNowAsync());
        await Until(() => Pauses.Count == 2);
        Assert.Equal((TimeSpan.FromSeconds(90), SyncState.Offline), (Pauses[^1], SyncService.Status.State));
        Biz.RetryAfter = TimeSpan.FromDays(3);
        await SyncService.SyncNowAsync();
        await Until(() => Pauses.Count == 3);
        Assert.Equal(TimeSpan.FromMinutes(10), Pauses[^1]); // not for ever
        Assert.Equal(["Bleibt"], Titles());

        (Biz.Trouble, Biz.RetryAfter) = (null, null);
        Assert.True(await SyncService.SyncNowAsync());
        Biz.RemoveDevice();
        Assert.False(await SyncService.SyncNowAsync());
        Assert.Equal((SyncState.Lost, "biz.example.com", false), (SyncService.Status.State, SyncService.Status.Host, SyncService.CanWrite));
        Assert.Equal(ConnectionState.Lost, ConnectionService.Find(connection.Id)!.State);
        Assert.Null(Session.Client);

        // the same person signs in again: the cache goes on where it was
        var calls = Biz.CallsOf("GET changes").Count;
        await SignIn(connection.Id);
        Assert.True(await SyncService.SyncNowAsync());
        Assert.StartsWith("?since=", Biz.CallsOf("GET changes")[calls].Query);
        Assert.Equal(["Bleibt"], Titles());
    }

    [Fact]
    public async Task A_connection_the_server_signed_off_shows_nothing_after_a_restart()
    {
        Notes.AddOnServer("Nicht mehr für dich");
        var connection = await Open();
        (Biz.Trouble, Biz.TroubleCode) = (HttpStatusCode.Unauthorized, ApiCodes.Unauthorized);
        Assert.False(await SyncService.SyncNowAsync());
        Assert.Equal(SyncState.Lost, SyncService.Status.State);
        Biz.GoOffline();
        await Restart();
        Assert.Null(Session.Me);
        Assert.Empty(Cache.All<NoteDto>());
        Assert.Equal((SyncState.Lost, "biz.example.com"), (SyncService.Status.State, SyncService.Status.Host));

        // the server takes the key again: the cache goes on where it was
        Biz.GoOnline();
        Biz.Trouble = null;
        var calls = Biz.CallsOf("GET changes").Count;
        Assert.Equal(ConnectionState.Connected, (await ConnectionService.CheckAsync(connection.Id)).State);
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Nicht mehr für dich"], Titles());
        Assert.StartsWith("?since=", Biz.CallsOf("GET changes")[calls].Query);
    }

    [Fact]
    public async Task The_cache_of_a_company_the_person_left_is_deleted()
    {
        var connection = await Open();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        Assert.True(await SyncService.SyncNowAsync());
        var (first, second) = (FileOf(connection), FileOf(connection, SampleCompany.OtherId));
        Assert.True(File.Exists(first) && File.Exists(second));

        // the company that is not open
        var both = Biz.Companies;
        Biz.Companies = [new MeCompanyChoiceDto(SampleCompany.OtherId, SampleCompany.OtherName)];
        await Session.RefreshAsync();
        await Until(() => !File.Exists(first));
        Assert.True(File.Exists(second));

        // the one that is open: its file is free only when its sync has ended
        Biz.Companies = both;
        await Session.RefreshAsync();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        Assert.True(await SyncService.SyncNowAsync());
        Biz.Companies = [new MeCompanyChoiceDto(SampleCompany.OtherId, SampleCompany.OtherName)];
        Biz.LastCompany = SampleCompany.OtherId;
        Assert.False(await SyncService.SyncNowAsync());
        await Until(() => !File.Exists(first));
        Assert.True(await SyncService.SyncNowAsync());
        Assert.True(File.Exists(second));
    }

    [Fact]
    public async Task A_cache_of_the_account_before_is_deleted_at_the_next_start()
    {
        var connection = await Open();
        await SyncService.StopAsync();
        CacheStore.Open(OwnerOf(connection) with { CompanyId = SampleCompany.OtherId, AccountId = Guid.NewGuid() }).Dispose(); // it was locked when the account changed
        var file = FileOf(connection, SampleCompany.OtherId);
        Assert.True(File.Exists(file));
        Biz.GoOffline(); // no answer of the server has a part in it
        await Restart();
        await Until(() => !File.Exists(file));
        Assert.True(File.Exists(FileOf(connection)));
    }

    [Fact]
    public async Task A_module_that_is_switched_off_hides_its_records_and_a_company_that_is_gone_gives_way()
    {
        Notes.AddOnServer("Versteckt");
        Biz.Notes(SampleCompany.OtherId).AddOnServer("Alpenklang");
        await Open();
        Biz.MoreModules = [];
        await SyncService.SyncNowAsync(); // the cursor is no good any more: rights or modules changed
        Assert.False(Session.HasModule("sample"));
        Assert.Empty(Cache.All<NoteDto>());
        Assert.Null(Cache.Find<NoteDto>(Notes.All[0].Id));
        Assert.Empty(Cache.Search("versteckt"));
        Biz.MoreModules = [FakeNotes.Module];
        await SyncService.SyncNowAsync();
        Assert.Equal(["Versteckt"], Titles());

        // the person may not work in this company any more
        Biz.Companies = [new MeCompanyChoiceDto(SampleCompany.OtherId, SampleCompany.OtherName)];
        Biz.LastCompany = SampleCompany.OtherId;
        Assert.False(await SyncService.SyncNowAsync());
        Assert.Equal(SampleCompany.OtherName, Session.Company?.Name);
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(["Alpenklang"], Titles());
        Assert.DoesNotContain(SyncState.Lost, States);
    }

    [Fact]
    public async Task Rebuilding_fills_everything_again()
    {
        var note = Notes.AddOnServer("Von vorn");
        var connection = await Open();
        Execute(FileOf(connection), "INSERT INTO Record VALUES ('sample', 'sample.note', 'f0000000-0000-0000-0000-000000000000', 9, '{}', 0, '')");
        Assert.True(await SyncService.SizeAsync() > 0);
        await SyncService.RebuildAsync();
        Assert.Equal("", Biz.CallsOf("GET changes")[^1].Query);
        Assert.Equal([note], Cache.All<NoteDto>());
        await SyncService.StopAsync();
        using var store = CacheStore.Open(OwnerOf(connection));
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task A_clock_that_jumps_neither_stops_the_sync_nor_the_cache()
    {
        AppClock.Pin(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Notes.AddOnServer("Eins");
        await Open();
        AppClock.Pin(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero)); // the clock was wrong
        Notes.AddOnServer("Zwei");
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal((AppClock.UtcNow, 2), (SyncService.Status.LastSync, Cache.Count<NoteDto>()));
        await Restart();
        await Until(() => Cache.Count<NoteDto>() == 2);
        Assert.Equal(AppClock.UtcNow, SyncService.Status.LastSync);
    }

    [Fact]
    public async Task Changing_company_syncing_and_disconnecting_at_the_same_time_leaves_no_trace()
    {
        Notes.AddOnServer("Klangwerk");
        Biz.Notes(SampleCompany.OtherId).AddOnServer("Alpenklang");
        for (var round = 0; round < 8; round++)
        {
            var connection = await Open();
            var foreign = 0;
            void Look(object? sender, CacheChangedEventArgs e)
            {
                var company = Session.Company?.Id; // the lists belong to the company of now, or are empty
                foreach (var note in Cache.All<NoteDto>())
                {
                    if (Session.Company?.Id == company && note.Title != (company == SampleCompany.Id ? "Klangwerk" : "Alpenklang"))
                    {
                        Interlocked.Increment(ref foreign);
                    }
                }
            }

            Cache.Changed += Look;
            var work = Enumerable.Range(0, 12).Select(at => Task.Run(async () =>
            {
                try
                {
                    await (at % 3 == 0 ? ConnectionService.ChooseCompanyAsync(at % 2 == 0 ? SampleCompany.OtherId : SampleCompany.Id) : SyncService.SyncNowAsync());
                }
                catch (BusinessException)
                {
                    // disconnected meanwhile
                }
            })).Append(round % 2 == 0 ? Task.Run(() => ConnectionService.DisconnectAsync(connection.Id)) : Task.CompletedTask);
            await Task.WhenAll(work);
            Cache.Changed -= Look;
            Assert.Equal(0, foreign);
            if (round % 2 == 0)
            {
                Assert.False(Directory.Exists(CacheStore.FolderOf(connection.Id)));
                Assert.Equal(SyncState.None, SyncService.Status.State);
            }
            else
            {
                Assert.True(await SyncService.SyncNowAsync());
                Assert.Equal([Session.Company!.Id == SampleCompany.Id ? "Klangwerk" : "Alpenklang"], Titles());
                await SyncService.StopAsync(); // the program ends in the middle of it
            }
        }

        Assert.DoesNotContain(Directory.EnumerateFiles(AppPaths.LogDirectory, "*.log").SelectMany(File.ReadLines), line => line.Contains("ERROR", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_search_finds_every_word_without_accents_and_the_titles_first()
    {
        var name = Notes.AddOnServer("Müller Hifi", "Röhrenverstärker");
        var text = Notes.AddOnServer("Lieferung", "für Muller, Höhe 12");
        await Open();
        Assert.Equal([name.Id, text.Id], Cache.Search("MULLER").Select(hit => hit.Id));
        Assert.Equal([text.Id], Cache.Search("  höhe müller ").Select(hit => hit.Id));
        Assert.Empty(Cache.Search("muller fehlt"));
        Assert.Empty(Cache.Search(" "));
        Assert.Single(Cache.Search("muller", limit: 1));
    }

    [Fact]
    public async Task The_cache_holds_no_key_and_the_log_no_words_of_the_server()
    {
        Notes.AddOnServer("Eins");
        await Open();
        Biz.Trouble = HttpStatusCode.InternalServerError;
        await SyncService.SyncNowAsync();
        Assert.True(Directory.EnumerateFiles(AppPaths.CacheDirectory, "*", SearchOption.AllDirectories).Any());
        foreach (var file in Directory.EnumerateFiles(AppPaths.DataDirectory, "*", SearchOption.AllDirectories))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            var content = await reader.ReadToEndAsync();
            Assert.DoesNotContain("mbz_", content);
            Assert.DoesNotContain("Words of the server", content);
        }
    }

    private static CacheOwner OwnerOf(Connection connection) => new(connection.Id, SampleCompany.Id, connection.AccountId, connection.ServerUrl);

    private static void Execute(string file, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
