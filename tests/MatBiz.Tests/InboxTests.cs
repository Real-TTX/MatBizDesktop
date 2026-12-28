using System.Net;
using System.Text;
using MatBiz.Contracts.Purchasing;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Tests;

/// <summary>The incoming folder: real files in a temporary folder, against the server in memory.</summary>
public sealed class InboxTests : SyncWorld, IDisposable
{
    private const string Call = "POST " + FakeImports.Path;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "matbiz-tests", "inbox-" + Guid.NewGuid().ToString("N"));
    private readonly List<Notice> _notices = [];

    public InboxTests()
    {
        Directory.CreateDirectory(_folder);
        AppClock.Pin(new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local)));
        Notices.Shown += Remember;
    }

    private static Guid Company => SampleCompany.Id;

    public new void Dispose()
    {
        Notices.Shown -= Remember;
        base.Dispose();
        Directory.Delete(_folder, recursive: true); // of the test, never of a person
    }

    [Fact]
    public async Task A_file_goes_up_once_and_moves_to_done()
    {
        await OpenFolderAsync();
        var content = Put("Rechnung 4711.pdf");
        var report = await InboxFolderService.RunOnceAsync();
        Assert.Equal("Rechnung 4711.pdf", Assert.Single(report.Taken).Name);
        Assert.Equal(["Erledigt/2026-12/Rechnung 4711.pdf"], Files());
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(_folder, "Erledigt", "2026-12", "Rechnung 4711.pdf")));
        var draft = Assert.Single(Biz.Imports.Drafts);
        Assert.Equal((Company, "Rechnung 4711.pdf"), (draft.Company, draft.Name));
        Assert.Equal(draft.Hash, Assert.Single(Biz.Imports.Keys)); // the same bytes have the same key, whatever happens in between
        Assert.Equal(Company.ToString("D"), Assert.Single(Biz.CallsOf(Call)).Company);

        // its notice leads to the draft
        var notice = Assert.Single(_notices);
        Assert.Equal((PurchasingDocuments.Invoice, draft.Document), (notice.Target?.Type, notice.Target!.Id!.Value));

        Assert.True((await InboxFolderService.RunOnceAsync()).IsEmpty);
        Assert.Single(Biz.CallsOf(Call));
        Assert.Single(_notices);
        Assert.Equal(AppClock.UtcNow, InboxFolderService.Status.LastRun);
    }

    [Fact]
    public async Task A_file_still_being_written_waits()
    {
        await OpenFolderAsync();
        Put("Scan.pdf");
        BeforeRepeat = () => File.AppendAllText(Path.Combine(_folder, "Scan.pdf"), "more\n%%EOF"); // between the two looks
        var report = await InboxFolderService.RunOnceAsync();
        Assert.Equal("Die Datei wird noch geschrieben.", Assert.Single(report.Left).Reason);
        BeforeRepeat = null;

        // the program that writes it still has it open
        using (new FileStream(Path.Combine(_folder, "Scan.pdf"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            if (OperatingSystem.IsWindows()) // only there somebody who writes keeps the others out
            {
                Assert.Equal("Die Datei wird noch geschrieben.", Assert.Single((await InboxFolderService.RunOnceAsync()).Left).Reason);
            }
        }

        // cut off in the middle: the copy over the network stopped
        File.WriteAllText(Path.Combine(_folder, "Scan.pdf"), "%PDF-1.7 half");
        File.WriteAllText(Path.Combine(_folder, "Rechnung.xml"), "<Invoice><Id>4711</I");
        report = await InboxFolderService.RunOnceAsync();
        Assert.Equal(2, report.Left.Count(file => file.Reason == "Die Datei ist noch nicht vollständig."));
        Assert.Empty(Biz.CallsOf(Call));
        Assert.Equal(["Rechnung.xml", "Scan.pdf"], Files());
        Assert.Empty(_notices);

        Put("Scan.pdf");
        Assert.Single((await InboxFolderService.RunOnceAsync()).Taken);
        Assert.Equal(["Erledigt/2026-12/Scan.pdf", "Rechnung.xml"], Files());

        // some programs write files without an end: as it was for ten minutes, it is one
        AppClock.Pin(AppClock.UtcNow + InboxFolderService.Patience);
        Assert.Single((await InboxFolderService.RunOnceAsync()).Taken);
        Assert.Equal(2, Biz.Imports.Drafts.Count);
    }

    [Fact]
    public async Task Offline_the_file_stays_and_goes_up_later()
    {
        await OpenFolderAsync();
        Put("Rechnung.pdf");
        Biz.GoOffline(); // the sync does not know yet
        var report = await InboxFolderService.RunOnceAsync();
        Assert.Single(report.Left);
        Assert.Equal(["Rechnung.pdf"], Files());

        await SyncService.SyncNowAsync();
        Assert.Equal(InboxState.Offline, InboxFolderService.Status.State);
        var calls = Biz.CallsOf(Call).Count;
        await InboxFolderService.RunOnceAsync();
        Assert.Equal(calls, Biz.CallsOf(Call).Count); // nobody is asked while the server is away
        Assert.Equal(["Rechnung.pdf"], Files());

        Biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Single((await InboxFolderService.RunOnceAsync()).Taken);
        Assert.Equal(["Erledigt/2026-12/Rechnung.pdf"], Files());
        Assert.Single(Biz.Imports.Drafts);
    }

    [Fact]
    public async Task A_refused_file_moves_to_errors_with_the_reason()
    {
        await OpenFolderAsync();
        Biz.Imports.IsWrong = name => name == "Falsch.pdf";
        Put("Falsch.pdf");
        Put("Richtig.pdf");
        var report = await InboxFolderService.RunOnceAsync();
        var refused = Assert.Single(report.Refused);
        Assert.Equal("Falsch.pdf", refused.Name);
        Assert.Single(report.Taken); // one that is refused holds up no other
        Assert.Equal(["Erledigt/2026-12/Richtig.pdf", "Fehler/Falsch.pdf", "Fehler/Falsch.pdf.txt"], Files());
        var reason = File.ReadAllText(Path.Combine(_folder, "Fehler", "Falsch.pdf.txt")).Trim();
        Assert.Equal(refused.Reason, reason);
        Assert.NotEmpty(reason); // the sentence of the server, as a page would show it
        Assert.True(Assert.Single(_notices).IsWarning);

        // put there again it is asked again, and its file does not cover the one from before
        Biz.Imports.IsWrong = _ => false;
        File.Move(Path.Combine(_folder, "Fehler", "Falsch.pdf"), Path.Combine(_folder, "Falsch.pdf"));
        Assert.Single((await InboxFolderService.RunOnceAsync()).Taken);
        Assert.Contains("Erledigt/2026-12/Falsch.pdf", Files());
    }

    [Fact]
    public async Task No_file_is_ever_deleted()
    {
        await OpenFolderAsync();
        var known = new Dictionary<string, byte[]>();
        void Add(string name, string words = "") => known[name] = Put(name, words);

        Biz.Imports.IsWrong = name => name.StartsWith("falsch", StringComparison.Ordinal);
        Add("a.pdf");
        Add("b.xml");
        Add("falsch.pdf");
        await RunAsync();

        Biz.TroubleOnly = Call;
        foreach (var trouble in new[] { HttpStatusCode.InternalServerError, HttpStatusCode.Forbidden, HttpStatusCode.BadGateway, HttpStatusCode.TooManyRequests, HttpStatusCode.RequestEntityTooLarge })
        {
            Biz.Trouble = trouble;
            Biz.TroubleCode = trouble == HttpStatusCode.RequestEntityTooLarge ? null : "trouble"; // the page of a proxy says nothing about the file
            Add($"{(int)trouble}.pdf");
            await RunAsync();
            Assert.Contains($"{(int)trouble}.pdf", Files());
        }

        Biz.Trouble = null;
        Biz.LostAnswers = 1;
        Add("lost.pdf");
        await RunAsync();
        Biz.GoOffline();
        Add("offline.pdf");
        await RunAsync();
        Biz.GoOnline();
        await SyncService.SyncNowAsync();
        AppClock.Pin(AppClock.UtcNow.AddHours(3));
        await RunAsync();
        Assert.Equal(known.Count, Files().Count(file => !file.EndsWith(".txt", StringComparison.Ordinal)));
        Assert.DoesNotContain(Files(), file => !file.Contains('/'));
        Assert.Equal(known.Count - 1, Biz.Imports.Drafts.Count);
        Assert.Equal(Biz.Imports.Drafts.Count, Biz.Imports.Drafts.Select(draft => draft.Hash).Distinct().Count());

        // each file is in exactly one of the three places, as it was
        async Task RunAsync()
        {
            await InboxFolderService.RunOnceAsync();
            var files = Files().Where(file => !file.EndsWith(".txt", StringComparison.Ordinal)).ToList();
            Assert.Equal(known.Keys.Order(StringComparer.Ordinal), files.Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal));
            Assert.All(files, file => Assert.Equal(known[Path.GetFileName(file)], File.ReadAllBytes(Path.Combine(_folder, file))));
            Assert.All(files.Where(file => file.StartsWith("Erledigt/", StringComparison.Ordinal)), file => Assert.Contains(Biz.Imports.Drafts, draft => draft.Name == Path.GetFileName(file))); // only after a yes
        }
    }

    [Fact]
    public async Task A_lost_answer_makes_no_second_draft()
    {
        await OpenFolderAsync();
        Put("Rechnung.pdf");
        Biz.LostAnswers = 1;
        Assert.Single((await InboxFolderService.RunOnceAsync()).Left);
        Assert.Equal(["Rechnung.pdf"], Files()); // nobody knows whether it worked, so it stays
        Assert.Single(Biz.Imports.Drafts);

        // the program ends before the next try
        await RestartAsync();
        AppClock.Pin(AppClock.UtcNow.AddHours(2));
        await InboxFolderService.RunOnceAsync();
        Assert.Single(Biz.Imports.Drafts);
        Assert.Equal(2, Biz.Imports.Keys.Count);
        Assert.Single(Biz.Imports.Keys.Distinct());
        Assert.Equal(["Erledigt/2026-12/Rechnung.pdf"], Files());
    }

    [Fact]
    public async Task A_program_that_ended_between_the_yes_and_the_move_only_moves()
    {
        await OpenFolderAsync();
        Put("Rechnung.pdf");
        File.WriteAllText(Path.Combine(_folder, "Erledigt"), "a file where the folder should be"); // the move does not work
        var report = await InboxFolderService.RunOnceAsync();
        Assert.Single(report.Taken);
        Assert.Equal("Die Datei ließ sich nicht verschieben.", Assert.Single(report.Left).Reason);
        await RestartAsync();
        File.Delete(Path.Combine(_folder, "Erledigt"));
        await InboxFolderService.RunOnceAsync();
        Assert.Equal(["Erledigt/2026-12/Rechnung.pdf"], Files());
        Assert.Single(Biz.CallsOf(Call)); // the server was not asked again
    }

    [Fact]
    public async Task The_same_file_again_makes_no_second_draft_and_covers_no_other()
    {
        await OpenFolderAsync();
        Put("Rechnung.pdf");
        await InboxFolderService.RunOnceAsync();
        Put("Rechnung.pdf"); // the same bytes
        Put("Kopie.pdf", "Rechnung.pdf");
        var report = await InboxFolderService.RunOnceAsync();
        Assert.Equal(["Kopie.pdf", "Rechnung.pdf"], report.Known);
        Put("Rechnung.pdf", "another invoice with the same name");
        await InboxFolderService.RunOnceAsync();
        Assert.Equal(["Erledigt/2026-12/Kopie.pdf", "Erledigt/2026-12/Rechnung (2).pdf", "Erledigt/2026-12/Rechnung (3).pdf", "Erledigt/2026-12/Rechnung.pdf"], Files());
        Assert.Equal(2, Biz.Imports.Drafts.Count);
    }

    [Fact]
    public async Task A_folder_that_vanishes_is_no_mistake_and_is_watched_again()
    {
        await OpenFolderAsync();
        Put("Rechnung.pdf");
        Directory.Move(_folder, _folder + "-away");
        Assert.True((await InboxFolderService.RunOnceAsync()).IsEmpty);
        Assert.Equal(InboxState.FolderMissing, InboxFolderService.Status.State);
        Assert.False(Directory.Exists(_folder)); // nobody makes one in its place
        Directory.Move(_folder + "-away", _folder);
        Assert.Single((await InboxFolderService.RunOnceAsync()).Taken);
        Assert.Equal(InboxState.Watching, InboxFolderService.Status.State);
    }

    [Fact]
    public async Task Too_large_wrong_and_unfinished_files_are_left_alone()
    {
        await OpenFolderAsync();
        using (var large = new FileStream(Path.Combine(_folder, "Katalog.pdf"), FileMode.CreateNew))
        {
            if (OperatingSystem.IsWindows())
            {
                Sparse(large); // no byte of it is written
            }

            large.SetLength(InboxFolderService.LargestFile + 1);
        }

        foreach (var name in new[] { "Notiz.txt", "Bild.png", "~Rechnung.pdf", ".Rechnung.pdf", "Rechnung.pdf.part" })
        {
            Put(name);
        }

        Directory.CreateDirectory(Path.Combine(_folder, "Privat"));
        File.WriteAllText(Path.Combine(_folder, "Privat", "Rechnung.pdf"), "%PDF %%EOF");
        var report = await InboxFolderService.RunOnceAsync();
        Assert.Equal(new InboxFile("Katalog.pdf", "Die Datei ist größer als 95 MB."), Assert.Single(report.Left));
        Assert.Empty(Biz.CallsOf(Call));
        Assert.Equal(7, Files().Count);
        Assert.All(Files(), file => Assert.DoesNotContain("Erledigt", file, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_the_right_nothing_goes_up_and_with_it_the_file_does()
    {
        await OpenFolderAsync();
        Put("Rechnung.pdf");
        var rights = SampleCompany.Me().Rights;

        // the server took the right away and this computer does not know yet: the no stands under its key for a day
        Biz.Rights = [.. rights.Where(right => right != PurchasingRights.InvoicesWrite)];
        Assert.Single((await InboxFolderService.RunOnceAsync()).Left);
        Assert.Equal(["Rechnung.pdf"], Files());
        await SyncService.SyncNowAsync();
        await Until(() => !InboxFolderService.IsAllowed);
        Assert.Equal(InboxState.NoRight, InboxFolderService.Status.State);
        Assert.Throws<BusinessException>(() => InboxFolderService.Set(_folder, true));
        await Assert.ThrowsAsync<BusinessException>(() => InboxFolderService.SendAsync([Path.Combine(_folder, "Rechnung.pdf")]));

        Biz.Rights = rights;
        await SyncService.SyncNowAsync();
        await Until(() => InboxFolderService.IsAllowed);
        Assert.Single((await InboxFolderService.LookAgainAsync()).Taken);
        Assert.Equal(["Erledigt/2026-12/Rechnung.pdf"], Files());
    }

    [Fact]
    public async Task Each_company_has_its_own_folder()
    {
        Biz.Rights = [.. SampleCompany.Me().Rights];
        await OpenFolderAsync();
        Put("Rechnung.pdf");
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        Assert.Null(InboxFolderService.Folder);
        await InboxFolderService.RunOnceAsync();
        Assert.Equal(["Rechnung.pdf"], Files());
        Assert.Empty(Biz.CallsOf(Call));
        await ConnectionService.ChooseCompanyAsync(Company);
        await SyncService.SyncNowAsync();
        Assert.Single((await InboxFolderService.RunOnceAsync()).Taken);
        Assert.Equal(Company, Assert.Single(Biz.Imports.Drafts).Company);
    }

    [Fact]
    public async Task Files_dropped_onto_a_page_go_up_and_stay_where_they_are()
    {
        await OpenFolderAsync();
        InboxFolderService.Set(_folder, isOn: false);
        var elsewhere = Path.Combine(_folder, "Schreibtisch");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "Rechnung.pdf"), "%PDF dropped %%EOF");
        File.WriteAllText(Path.Combine(elsewhere, "Brief.docx"), "no invoice");
        var report = await InboxFolderService.SendAsync([Path.Combine(elsewhere, "Rechnung.pdf"), Path.Combine(elsewhere, "Brief.docx")]);
        Assert.Single(report.Taken);
        Assert.Equal("Nur PDF- und XML-Dateien gehen.", Assert.Single(report.Left).Reason);
        Assert.Equal(["Schreibtisch/Brief.docx", "Schreibtisch/Rechnung.pdf"], Files());
        Assert.Empty(_notices); // the page says it
        Assert.Single((await InboxFolderService.SendAsync([Path.Combine(elsewhere, "Rechnung.pdf")])).Known);
        Assert.Single(Biz.Imports.Drafts);
    }

    [Fact]
    public async Task A_new_file_is_seen_without_anybody_asking()
    {
        await OpenFolderAsync();
        InboxFolderService.Start();
        await Until(() => InboxFolderService.Status.LastRun is not null);
        Put("Rechnung.pdf");
        await Until(() => Files().SequenceEqual(["Erledigt/2026-12/Rechnung.pdf"]));
        Assert.Single(Biz.Imports.Drafts);
        InboxFolderService.Stop();
    }

    /// <summary>What the person switches off is off: the file that is under way ends and is put away where it lies, and no other one begins.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_change_of_the_setting_stops_the_pass_that_runs(bool isOtherFolder)
    {
        await OpenFolderAsync();
        Put("1.pdf");
        Put("2.pdf");
        Put("3.pdf");
        var held = Biz.HoldCall(Call);
        var pass = InboxFolderService.RunOnceAsync();
        await Until(() => Biz.CallsOf(Call).Count == 1);
        var other = Path.Combine(_folder, "Andere");
        Directory.CreateDirectory(other);
        InboxFolderService.Set(isOtherFolder ? other : _folder, isOn: isOtherFolder);
        held.SetResult();
        var report = await pass;
        Assert.Equal("1.pdf", Assert.Single(report.Taken).Name);
        Assert.Empty(report.Left);
        Assert.Single(Biz.CallsOf(Call));
        Assert.Equal(["2.pdf", "3.pdf", "Erledigt/2026-12/1.pdf"], Files());
        Assert.Equal(isOtherFolder ? InboxState.Watching : InboxState.Off, InboxFolderService.Status.State);
        Assert.Null(InboxFolderService.Status.LastRun); // it was not looked through to its end
    }

    [Fact]
    public async Task Switched_off_and_on_again_in_the_middle_begins_anew()
    {
        await OpenFolderAsync();
        Put("1.pdf");
        Put("2.pdf");
        var held = Biz.HoldCall(Call);
        var pass = InboxFolderService.RunOnceAsync();
        await Until(() => Biz.CallsOf(Call).Count == 1);
        InboxFolderService.Set(_folder, isOn: false);
        InboxFolderService.Set(_folder, isOn: true);
        held.SetResult();
        await pass;
        Assert.Single(Biz.CallsOf(Call));
        Assert.Single((await InboxFolderService.RunOnceAsync()).Taken);
        Assert.Equal(["Erledigt/2026-12/1.pdf", "Erledigt/2026-12/2.pdf"], Files());
    }

    /// <summary>A Mac and a share allow names that would break the form; a file nobody expected anything of holds up no other.</summary>
    [Fact]
    public async Task A_name_or_a_file_that_makes_trouble_holds_up_no_other()
    {
        Assert.Equal("Rechnung _März_ 4711_.pdf", InboxFolderService.SafeName("Rechnung \"März\" 4711\n.pdf"));
        var connection = await OpenFolderAsync();
        var content = Put("a.pdf");
        Put("b.pdf");
        Put("c.pdf");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));
        InboxStore.Save(connection.Id, Company, new InboxEntry(hash, InboxStep.Sent, "Rechnung \"4711\".pdf", 0)); // written down before the program ended
        Biz.Imports.IsWrong = name => name == "b.pdf" ? throw new InvalidOperationException("nobody expected this") : false;
        var report = await InboxFolderService.RunOnceAsync();
        Assert.Equal(["a.pdf", "c.pdf"], report.Taken.Select(file => file.Name));
        Assert.Equal("Rechnung _4711_.pdf", Biz.Imports.Drafts[0].Name);
        Assert.Equal(new InboxFile("b.pdf", "Mit dieser Datei stimmt etwas nicht, sie bleibt liegen."), Assert.Single(report.Left));
        Assert.Equal(["Erledigt/2026-12/a.pdf", "Erledigt/2026-12/c.pdf", "b.pdf"], Files());

        // the same for files somebody drops
        var dropped = await InboxFolderService.SendAsync([Path.Combine(_folder, "b.pdf"), Path.Combine(_folder, "Erledigt", "2026-12", "c.pdf")]);
        Assert.Equal(("b.pdf", "c.pdf"), (Assert.Single(dropped.Left).Name, Assert.Single(dropped.Known)));
    }

    /// <summary>Nobody tries a dropped file again by itself, so it never waits, and no sentence says that it does.</summary>
    [Fact]
    public async Task A_dropped_file_never_waits_for_a_later_try()
    {
        await OpenFolderAsync();
        InboxFolderService.Set(_folder, isOn: false);
        var file = Path.Combine(_folder, "Rechnung.pdf");
        Put("Rechnung.pdf");
        Biz.TroubleOnly = Call;
        Biz.Trouble = HttpStatusCode.InternalServerError;
        Biz.TroubleCode = "trouble";
        Assert.Contains("versuch es später noch einmal", Assert.Single((await InboxFolderService.SendAsync([file])).Left).Reason, StringComparison.Ordinal);
        Biz.Trouble = null;
        Assert.Single((await InboxFolderService.SendAsync([file])).Taken); // at once

        // a PDF without an end goes too, as it is the same a moment later
        File.WriteAllText(file, "%PDF-1.7 without an end");
        Assert.Single((await InboxFolderService.SendAsync([file])).Taken);
        File.WriteAllText(file, "%PDF-1.7 half");
        BeforeRepeat = () => File.AppendAllText(file, " more");
        Assert.Contains("noch einmal her", Assert.Single((await InboxFolderService.SendAsync([file])).Left).Reason, StringComparison.Ordinal);
        BeforeRepeat = null;
        Assert.Equal(["Rechnung.pdf"], Files());
    }

    [Fact]
    public async Task A_drop_stops_where_a_pass_would_and_names_what_did_not_go()
    {
        await OpenFolderAsync();
        InboxFolderService.Set(_folder, isOn: false);
        var files = Enumerable.Range(1, 7).Select(number => Path.Combine(_folder, $"{number}.pdf")).ToList();
        files.ForEach(file => Put(Path.GetFileName(file)));
        Biz.TroubleOnly = Call;
        Biz.TroubleCode = "trouble";
        foreach (var trouble in new[] { HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests })
        {
            Biz.Trouble = trouble;
            var before = Biz.CallsOf(Call).Count;
            var stopped = await InboxFolderService.SendAsync(files);
            Assert.Equal(before + 1, Biz.CallsOf(Call).Count);
            Assert.Equal(files.Select(file => Path.GetFileName(file)), stopped.Left.Select(file => file.Name));
            Assert.Single(stopped.Left.Select(file => file.Reason).Distinct());
        }

        Biz.Trouble = null;
        Biz.Imports.IsWrong = name => name != "2.pdf";
        var told = (await InboxFolderService.SendAsync(files)).Told().Split('\n');
        Assert.Equal(7, told.Length);
        Assert.Equal(("„2.pdf“ ist als Entwurf angekommen.", "und 1 weitere"), (told[0], told[^1]));
        Assert.Equal(["1.pdf", "3.pdf", "4.pdf", "5.pdf", "6.pdf"], told[1..^1].Select(line => line.Split(": ")[0]));
        Assert.All(told[1..^1], line => Assert.True(line.Length > 10, line));

        // no line any more
        Biz.Imports.IsWrong = _ => false;
        Biz.GoOffline();
        var calls = Biz.CallsOf(Call).Count;
        Assert.Equal(7, (await InboxFolderService.SendAsync(files)).Left.Count);
        Assert.InRange(Biz.CallsOf(Call).Count - calls, 0, 2); // the call and its one repetition
    }

    [Fact]
    public async Task A_refusal_is_told_once_however_often_the_move_fails()
    {
        await OpenFolderAsync();
        Biz.Imports.IsWrong = _ => true;
        Put("Falsch.pdf");
        File.WriteAllText(Path.Combine(_folder, "Fehler"), "a file where the folder should be");
        Assert.Single((await InboxFolderService.RunOnceAsync()).Refused);
        for (var pass = 0; pass < 3; pass++)
        {
            var again = await InboxFolderService.RunOnceAsync();
            Assert.Empty(again.Refused);
            Assert.StartsWith("Abgelehnt, und die Datei ließ sich nicht verschieben: ", Assert.Single(again.Left).Reason, StringComparison.Ordinal);
        }

        Assert.Single(_notices);
        Assert.Single(Biz.CallsOf(Call));
        File.Delete(Path.Combine(_folder, "Fehler"));
        await InboxFolderService.RunOnceAsync();
        Assert.Equal(["Fehler/Falsch.pdf", "Fehler/Falsch.pdf.txt"], Files());
        Assert.Single(_notices);
    }

    /// <summary>What the server said once may be over: the drop asks it again. The folder then only puts its own file away, and says nothing a second time.</summary>
    [Fact]
    public async Task A_dropped_file_is_asked_about_again_whatever_was_said_before()
    {
        await OpenFolderAsync();
        Biz.Imports.IsWrong = _ => true;
        Put("Rechnung.pdf");
        File.WriteAllText(Path.Combine(_folder, "Fehler"), "a file where the folder should be");
        Assert.Single((await InboxFolderService.RunOnceAsync()).Refused);
        Assert.Single(_notices);
        var elsewhere = Path.Combine(_folder, "Schreibtisch");
        Directory.CreateDirectory(elsewhere);
        var file = Path.Combine(elsewhere, "Rechnung.pdf");
        File.Move(Path.Combine(_folder, "Rechnung.pdf"), file);

        Assert.Single((await InboxFolderService.SendAsync([file])).Refused); // still wrong: asked, and said by the server of today
        Assert.Equal(2, Biz.CallsOf(Call).Count);
        Biz.Imports.IsWrong = _ => false;
        Assert.Single((await InboxFolderService.SendAsync([file])).Taken);
        Assert.Equal((3, 3), (Biz.CallsOf(Call).Count, Biz.Imports.Keys.Distinct().Count()));
        Assert.Single(Biz.Imports.Drafts);

        File.Copy(file, Path.Combine(_folder, "Rechnung.pdf"));
        await InboxFolderService.RunOnceAsync();
        Assert.Equal(["Erledigt/2026-12/Rechnung.pdf", "Fehler", "Schreibtisch/Rechnung.pdf"], Files());
        Assert.Equal((3, 1), (Biz.CallsOf(Call).Count, _notices.Count));
    }

    /// <summary>A share that is there and can not be listened at: the folder is looked through every minute, and never one time after the other without a rest.</summary>
    [Fact]
    public async Task A_watcher_that_fails_starts_no_loop()
    {
        var (watchers, rests) = (0, 0);
        BeforeRepeat = () => Interlocked.Increment(ref rests);
        InboxFolderService.NewWatcher = path =>
        {
            var watcher = new DeafWatcher(path);
            if (Interlocked.Increment(ref watchers) > 50)
            {
                InboxFolderService.Stop(); // else it would never end
            }

            _ = Task.Run(watcher.Fail);
            return watcher;
        };
        try
        {
            await OpenFolderAsync();
            var before = rests;
            InboxFolderService.Start();
            await Until(() => Pauses.Contains(InboxFolderService.Interval));
            await Task.Delay(300);
            Assert.InRange(watchers, 1, 2);
            Assert.InRange(rests - before, 1, 4); // each pass is followed by one

            // what comes meanwhile is found when the minute is over, and then it is listened again
            Put("Rechnung.pdf");
            AppClock.Pin(AppClock.UtcNow + InboxFolderService.Interval);
            var known = watchers;
            EndPause();
            await Until(() => Files().SequenceEqual(["Erledigt/2026-12/Rechnung.pdf"]) && watchers > known);
        }
        finally
        {
            InboxFolderService.Stop();
            InboxFolderService.NewWatcher = path => new FileSystemWatcher(path);
        }
    }

    private sealed class DeafWatcher(string path) : FileSystemWatcher(path)
    {
        public void Fail() => OnError(new ErrorEventArgs(new IOException("The network name is no longer available.")));
    }

    private static async Task RestartAsync()
    {
        InboxFolderService.Reset();
        await Restart();
        Assert.True(await SyncService.SyncNowAsync());
    }

    private async Task<Connection> OpenFolderAsync()
    {
        var connection = await Open();
        InboxFolderService.Set(_folder, isOn: true);
        Assert.Equal(InboxState.Watching, InboxFolderService.Status.State);
        return connection;
    }

    private byte[] Put(string name, string? words = null)
    {
        var content = Encoding.UTF8.GetBytes(name.EndsWith(".xml", StringComparison.Ordinal) ? $"<Invoice>{words ?? name}</Invoice>\n" : $"%PDF-1.7\n{(string.IsNullOrEmpty(words) ? name : words)}\n%%EOF\n");
        File.WriteAllBytes(Path.Combine(_folder, name), content);
        return content;
    }

    private List<string> Files() => [.. Directory.EnumerateFiles(_folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .Select(file => Path.GetRelativePath(_folder, file).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private void Remember(object? sender, Notice notice) => _notices.Add(notice);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Sparse(FileStream file) => _ = DeviceIoControl(file.SafeFileHandle, 0x900C4, 0, 0, 0, 0, out _, 0);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, nint input, int inputSize, nint output, int outputSize, out int returned, nint overlapped);
}
