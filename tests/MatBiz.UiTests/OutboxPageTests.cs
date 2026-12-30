using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Domain.Documents;
using MatBiz.Pages;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>Drafts without the server as a person writes them: the form, the lists, the foot of the menu, "Nicht übertragen" and what asks before they are lost.</summary>
public sealed partial class OutboxPageTests : RecordWorld
{
    private const string Quotes = "POST sales/quotes";

    public OutboxPageTests()
    {
        SamplePaper.Use();
        Documents.AddSample();
        EndingHint.WaitsForTests = true;
    }

    private FakeDocuments Documents => Biz.Records().Documents;

    public override void Dispose()
    {
        EndingHint.Cancel();
        EndingHint.WaitsForTests = false;
        SampleAnswers.Paper = null;
        base.Dispose();
    }

    private async Task GoOfflineAsync(MainWindow window)
    {
        Biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        await SettledAsync(window);
    }

    private async Task GoOnlineAsync(MainWindow window)
    {
        Biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        await SettledAsync(window);
    }

    private static async Task<DocumentForm> FormAsync(MainWindow window, string type, Guid id)
    {
        window.OpenRecord(type, id);
        await SettledAsync(window);
        return Assert.IsType<DocumentForm>(window.CurrentPage);
    }

    private static async Task SaveAsync(MainWindow window, DocumentForm form)
    {
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Page.Message.HasMessage);
        await SettledAsync(window);
    }

    /// <summary>A changed draft of the server that is in conflict.</summary>
    private async Task<(Guid Id, OutboxEntry Entry)> ConflictAsync(MainWindow window)
    {
        var id = SampleCompany.IdOf(SampleCompany.ConflictOrder);
        var form = await FormAsync(window, DocumentKinds.Order, id);
        await GoOfflineAsync(window);
        form.SubjectBox.Text = "Von mir";
        await SaveAsync(window, form);
        window.ShowToday();
        Documents.Change(id, document => document with { Subject = "Von Bernd" });
        await GoOnlineAsync(window);
        return (id, Assert.Single(Outbox.Entries(OutboxState.Conflict)));
    }

    // ---------------------------------------------------------------------------------------------------------------- writing

    [AvaloniaFact]
    public async Task A_draft_made_offline_waits_and_then_is_an_ordinary_draft()
    {
        var window = await OpenAsync();
        await TestData.UntilAsync(() => Lookups.NewDocument(DocumentKinds.Quote) is not null);
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.QuotesKey);
        await GoOfflineAsync(window);
        Assert.Null(window.SyncState.DraftsText);
        Assert.True(list.NewButton.IsEnabled);
        WindowTests.Click(list.NewButton);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        form.ContactPicker.Pick(new PickEntry(Hotel, "Hotel Hafenblick KG", ""));
        await SettledAsync(window);
        form.SubjectBox.Text = "Lautsprecher für die Bar";
        WindowTests.Click(form.Lines.NewButton); // saves the head first, here too
        await SettledAsync(window);
        var line = Assert.IsType<DocumentLineForm>(window.CurrentPage);
        line.ItemPicker!.Pick(new PickEntry(Turntable, "Plattenspieler PS-200", ""));
        await SettledAsync(window);
        Assert.Equal("749,00", line.PriceBox.Text);
        Assert.Equal("Grundpreis: Preise für Mengen und Kunden kennt nur der Server.", line.PriceNote); // nobody makes up what the hotel pays
        TestData.Keep(window, "outbox-line-offline");
        line.QuantityBox.Text = "2";
        WindowTests.Click(line.SaveButton);
        await SettledAsync(window);
        Assert.Same(form, window.CurrentPage);

        var entry = Assert.Single(Outbox.Entries());
        Assert.Equal("Ohne Netz gespeichert. Preise und Bestand können sich bis zum Abgleich ändern.", form.WaitingBar.Text);
        Assert.Contains("Entwurf vom 14.12., 09:47", form.Page.Title, StringComparison.Ordinal);
        Assert.Equal("1 Entwurf wartet", window.SyncState.DraftsText);
        Assert.False(window.SyncState.AreDraftsStuck);
        Assert.Null(form.ActionButton("send")); // what only the server does is not offered
        Assert.False(form.BrowserButton.IsVisible);
        TestData.Keep(window, "outbox-form-offline");
        window.GoBack();
        await SettledAsync(window);
        Assert.Same(list, window.CurrentPage);
        list.List.Table.SelectedItem = DocumentService.RowOf(entry.RecordId);
        await SettledAsync(window);
        Assert.Contains(TextsOf(list), text => text == "Wartet auf Abgleich");
        TestData.Keep(window, "outbox-list-offline");
        form = await FormAsync(window, DocumentKinds.Quote, entry.RecordId);

        await GoOnlineAsync(window);
        await TestData.UntilAsync(() => form.WaitingBar.Text is null);
        var there = Documents.Find(entry.RecordId);
        Assert.Equal(("Lautsprecher für die Bar", 1498m), (there.Subject, there.Totals.Net));
        Assert.Contains(there.Number!, form.Page.Title, StringComparison.Ordinal);
        await TestData.UntilAsync(() => form.ActionButton("send") is not null && form.BrowserButton.IsVisible);
        Assert.Null(window.SyncState.DraftsText);
        window.GoBack();
        await SettledAsync(window);
        Assert.DoesNotContain(TextsOf(list), text => text == "Wartet auf Abgleich");
        Assert.Contains(TextsOf(list), text => text == there.Number);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task What_is_typed_while_the_draft_arrives_stays_and_goes_onto_it()
    {
        var window = await OpenAsync();
        var id = SampleCompany.IdOf(SampleCompany.OpenOrder);
        var form = await FormAsync(window, DocumentKinds.Order, id);
        await GoOfflineAsync(window);
        form.SubjectBox.Text = "Eins";
        await SaveAsync(window, form);
        var held = Biz.HoldCall($"PUT sales/orders/{id:D}");
        Biz.GoOnline();
        var run = SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => Outbox.EntryOf(id) is { } entry && Outbox.IsOnTheWay(entry));
        form.SubjectBox.Text = "Zwei";
        await TestData.SettleAsync();
        Assert.False(form.SaveButton.IsEnabled); // it would change what is on its way
        held.SetResult();
        await run;
        await SettledAsync(window);
        await TestData.UntilAsync(() => form.WaitingBar.Text is null && form.SaveButton.IsEnabled);
        Assert.Equal("Zwei", form.SubjectBox.Text);
        Assert.Null(form.Conflict.Text);
        Assert.Equal("Eins", Documents.Find(id).Subject);
        Assert.Equal(Documents.Find(id).Revision, form.Document!.Revision); // behind the input stands the document of the server
        Assert.NotNull(form.ActionButton("confirm"));
        await SaveAsync(window, form);
        Assert.Equal("Zwei", Documents.Find(id).Subject);
        Assert.Empty(Outbox.Entries());
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_line_without_a_known_price_is_not_saved_until_somebody_types_it()
    {
        Biz.Records().Rewrite(Biz.Records().Items.Single(item => item.Id == Turntable) with { SalesPrice = null });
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
        await SettledAsync(window);
        Assert.Same(line, window.CurrentPage);
        Assert.Equal("Ohne Netz ist kein Preis bekannt, trag ihn ein.", line.PriceNote);
        Assert.Empty(Outbox.Entries());
        line.PriceBox.Text = "85";
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => Outbox.Count == 1);
        Assert.Equal(85m, Outbox.DocumentOf(Outbox.Entries()[0])!.Lines[^1].UnitPrice);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_line_whose_answer_got_lost_waits_and_is_there_once()
    {
        var window = await OpenAsync();
        var draft = Documents.Find(SampleCompany.IdOf(193));
        await FormAsync(window, DocumentKinds.Quote, draft.Id);
        var line = new DocumentLineForm(DocumentService.Find(draft.Id, DocumentKinds.Quote)!, null, DocumentLineKind.Item);
        window.Show(DocumentKinds.QuotesKey, line);
        await SettledAsync(window);
        line.NameBox.Text = "Aufbau";
        line.PriceBox.Text = "85";
        Biz.LostAnswers = 2;
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is not DocumentLineForm); // it is safe here, whether the next sync has sent it already or not
        await GoOnlineAsync(window);
        Assert.Empty(Outbox.Entries());
        Assert.Equal(draft.Lines.Count + 1, Documents.Find(draft.Id).Lines.Count);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task With_the_switch_off_the_forms_only_read_offline()
    {
        var window = await OpenAsync();
        window.ShowSettings(SettingsPage.AdvancedTab);
        await SettledAsync(window);
        var toggle = window.SettingsPage.GetVisualDescendants().OfType<ToggleSwitch>().Single(control => control.Name == "OfflineDraftsSwitch");
        Assert.True(toggle.IsChecked);
        toggle.IsChecked = false;
        await TestData.SettleAsync();
        Assert.False(SettingsService.Get().AllowOfflineDrafts);
        var form = await FormAsync(window, DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.OpenOrder));
        await GoOfflineAsync(window);
        await TestData.UntilAsync(() => !form.SaveButton.IsEnabled);
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.QuotesKey);
        Assert.False(list.NewButton.IsEnabled);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the page

    [AvaloniaFact]
    public async Task The_conflict_page_compares_both_versions_and_overwrites_nothing()
    {
        var window = await OpenAsync();
        var (id, entry) = await ConflictAsync(window);
        var count = Documents.All.Count;
        Assert.True(window.SyncState.AreDraftsStuck);
        WindowTests.Click(window.SyncState.DraftsButton);
        await SettledAsync(window);
        var page = Assert.IsType<OutboxPage>(window.CurrentPage);
        page.Table.SelectedItem = entry;
        await SettledAsync(window);
        Assert.False(page.RetryButton.IsEnabled);
        Assert.True(page.CompareButton.IsEnabled && page.NewButton.IsEnabled && page.DiscardButton.IsEnabled);
        TestData.Keep(window, "outbox-page");
        WindowTests.Click(page.CompareButton);
        await SettledAsync(window);
        var compare = Assert.IsType<DocumentComparePage>(window.CurrentPage);
        Assert.Equal(("Von mir", "Von Bernd", true), compare.Rows.Where(row => row.Label == "Betreff").Select(row => (row.Mine, row.Theirs, row.IsDifferent)).Single());
        Assert.False(compare.Rows.Single(row => row.Label == "Brutto").IsDifferent);
        Assert.Contains(compare.Rows, row => row.Section == "Positionen");
        Assert.DoesNotContain(compare.GetVisualDescendants(), control => control is TextBox); // only to read
        TestData.Keep(window, "outbox-compare");

        WindowTests.Click(compare.NewButton);
        WindowTests.Click(compare.NewButton);
        await TestData.UntilAsync(() => window.CurrentPage is DocumentForm);
        await SettledAsync(window);
        Assert.Equal(count + 1, Documents.All.Count);
        Assert.Equal("Von Bernd", Documents.Find(id).Subject);
        Assert.Equal("Von mir", Assert.Single(Documents.All, document => document.Subject == "Von mir").Subject);
        Assert.Empty(Outbox.Entries());
        Assert.Null(window.SyncState.DraftsText);
        window.GoBack(); // the comparison is no place to come back to
        await SettledAsync(window);
        Assert.IsNotType<DocumentComparePage>(window.CurrentPage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_form_in_conflict_shows_the_server_and_leads_to_the_comparison()
    {
        var window = await OpenAsync();
        var (id, _) = await ConflictAsync(window);
        var form = await FormAsync(window, DocumentKinds.Order, id);
        Assert.Equal("Von Bernd", form.SubjectBox.Text);
        Assert.Equal("Deine Änderung ist nicht übertragen, am Server steht inzwischen eine andere.", form.WaitingBar.Text);
        TestData.Keep(window, "outbox-form-conflict");
        WindowTests.Click(form.WaitingBar.OpenButton);
        await SettledAsync(window);
        Assert.IsType<DocumentComparePage>(window.CurrentPage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_refused_draft_is_sent_again_or_discarded_after_a_question()
    {
        var window = await OpenAsync();
        var id = SampleCompany.IdOf(193);
        var form = await FormAsync(window, DocumentKinds.Quote, id);
        await GoOfflineAsync(window);
        form.SubjectBox.Text = "Anders";
        await SaveAsync(window, form);
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.UnprocessableEntity, "PUT sales/quotes", "required");
        await GoOnlineAsync(window);
        await TestData.UntilAsync(() => form.WaitingBar.Text?.StartsWith("Nicht übertragen: ", StringComparison.Ordinal) == true);
        window.ShowOutbox();
        await SettledAsync(window);
        var page = Assert.IsType<OutboxPage>(window.CurrentPage);
        page.Table.SelectedItem = Assert.Single(Outbox.Entries(OutboxState.Refused));
        await SettledAsync(window);
        WindowTests.Click(page.RetryButton);
        await SettledAsync(window);
        Assert.Single(Outbox.Entries(OutboxState.Refused)); // no again
        Assert.NotNull(page.Table.SelectedItem); // another key, the same row

        WindowTests.Click(page.DiscardButton);
        await AnswerAsync(false);
        await SettledAsync(window);
        Assert.Equal(1, Outbox.Count);
        WindowTests.Click(page.DiscardButton);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => Outbox.Count == 0);
        await SettledAsync(window);
        Assert.False(page.DiscardButton.IsEnabled);
        Assert.NotEqual("Anders", DocumentService.RowOf(id)!.Subject);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task What_is_on_its_way_can_neither_be_sent_nor_discarded()
    {
        var window = await OpenAsync();
        await GoOfflineAsync(window);
        await DocumentService.SaveDraftAsync(DocumentKinds.Quote, null, new DocumentInput { DocumentDate = AppClock.Today, Currency = "EUR", Contact = new DocumentPartyDto { Name = "Bar", Country = "DE" } }, 0, new WriteAttempt());
        window.ShowOutbox();
        await SettledAsync(window);
        var page = Assert.IsType<OutboxPage>(window.CurrentPage);
        page.Table.SelectedItem = Outbox.Entries()[0];
        await SettledAsync(window);
        Assert.True(page.RetryButton.IsEnabled && page.DiscardButton.IsEnabled);
        WindowTests.Click(page.RetryButton);
        await TestData.UntilAsync(() => page.Page.Message.HasMessage); // the server is not there
        var held = Biz.HoldCall(Quotes);
        Biz.GoOnline();
        var run = SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => Outbox.Entries() is [var entry] && Outbox.IsOnTheWay(entry));
        await TestData.UntilAsync(() => !page.RetryButton.IsEnabled && !page.DiscardButton.IsEnabled && !page.NewButton.IsEnabled);
        held.SetResult();
        await run;
        await TestData.UntilAsync(() => page.Table.SelectedItem is null);
        Assert.Contains(TextsOf(page), text => text == "Alles ist übertragen.");
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- nothing is lost without a word

    [AvaloniaFact]
    public async Task Disconnecting_with_waiting_drafts_asks_first()
    {
        var window = await OpenAsync();
        await GoOfflineAsync(window);
        await DocumentService.SaveDraftAsync(DocumentKinds.Quote, null, new DocumentInput { DocumentDate = AppClock.Today, Currency = "EUR", Contact = new DocumentPartyDto { Name = "Bar", Country = "DE" } }, 0, new WriteAttempt());
        var connection = ConnectionService.Current!;
        var no = ConnectionViews.DisconnectAsync(window, connection);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Contains("1 Entwurf wartet noch", TextsOf(ConfirmDialog.Current!));
        TestData.Keep(ConfirmDialog.Current!, "outbox-disconnect");
        ConfirmDialog.Current!.Answer(false);
        Assert.False(await no);
        Assert.Equal(1, Outbox.Count);
        Assert.Single(ConnectionService.List());

        var yes = ConnectionViews.DisconnectAsync(window, connection);
        await AnswerAsync(true);
        await AnswerAsync(true); // the server is not there: "nur hier trennen"
        Assert.True(await yes);
        Assert.Empty(ConnectionService.List());
        Assert.False(Directory.Exists(Path.Combine(AppPaths.OutboxDirectory, connection.Id.ToString("D"))));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Another_account_is_taken_only_after_the_question_about_the_drafts()
    {
        var window = await OpenAsync();
        await GoOfflineAsync(window);
        await DocumentService.SaveDraftAsync(DocumentKinds.Quote, null, new DocumentInput { DocumentDate = AppClock.Today, Currency = "EUR", Contact = new DocumentPartyDto { Name = "Bar", Country = "DE" } }, 0, new WriteAttempt());
        Biz.RemoveDevice();
        Biz.GoOnline();
        await SyncService.SyncNowAsync();
        Biz.Account = "bernd@klangwerk.example";
        var id = ConnectionService.List()[0].Id;
        window.ShowConnection(id);
        await SettledAsync(window);
        var form = Assert.IsType<ConnectionForm>(window.CurrentPage);
        foreach (var isYes in new[] { false, true })
        {
            var signIn = form.SignInAsync();
            await TestData.UntilAsync(() => Data.Opened.Count > 0);
            Biz.Approve();
            await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
            Assert.Contains("1 Entwurf wartet noch", TextsOf(ConfirmDialog.Current!));
            ConfirmDialog.Current!.Answer(isYes);
            await signIn;
            await TestData.SettleAsync();
            Assert.Equal(isYes ? 0 : 1, Outbox.CountOf(id).Count);
            Assert.Equal(isYes ? "bernd@klangwerk.example" : "anna@klangwerk.example", ConnectionService.Find(id)!.AccountName);
            Data.Opened.Clear();
        }

        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Ending_with_waiting_drafts_says_it_and_asks_nothing()
    {
        var window = await OpenAsync();
        NoticeWindows.Start(_ => { });
        var ended = 0;
        EndingHint.End(window, () => ended++);
        Assert.Equal(1, ended); // nothing waits, nothing is said
        Assert.Empty(Data.Shown);

        await GoOfflineAsync(window);
        await DocumentService.SaveDraftAsync(DocumentKinds.Quote, null, new DocumentInput { DocumentDate = AppClock.Today, Currency = "EUR", Contact = new DocumentPartyDto { Name = "Bar", Country = "DE" } }, 0, new WriteAttempt());
        EndingHint.End(window, () => ended++);
        await TestData.SettleAsync();
        Assert.Equal((1, false), (ended, window.IsVisible));
        Assert.Equal("1 Entwurf wartet", Assert.Single(Data.Shown).Notice.Title);
        Assert.Null(ConfirmDialog.Current);
        EndingHint.Finish();
        Assert.Equal(2, ended);
        Assert.Equal(1, Outbox.Count);

        // somebody starts MatBiz again in that moment
        EndingHint.End(window, () => ended++);
        EndingHint.Cancel();
        EndingHint.Finish();
        Assert.Equal(2, ended);
        WindowTests.Close(window);
    }

    private static List<string> TextsOf(Control control) => [.. control.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)).Select(text => text.Text!)];
}
