using Avalonia.Controls;
using Avalonia.Input;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Platform;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// "Nicht übertragen": the drafts that were written without the server and are not there yet, each with what is in its way. Most of them go by themselves; the page is for the ones that need a
/// person. It shows the open company, whichever that is.
/// </summary>
internal sealed class OutboxPage : UserControl, ITakesFocus
{
    private readonly InfoBar _trouble = new();
    private readonly Button _folderButton = Ui.Button("folder-open", T("Ordner öffnen", "Open folder"));
    private readonly DockPanel _troubleRow;
    private (int Count, bool IsUnclear)? _lost = (0, false); // what waits while nobody is signed in; null: it is being counted
    private readonly HoldWatch _holds;
    private bool _isBusy;

    public OutboxPage()
    {
        _holds = new HoldWatch(this, UpdateActions);
        Table = new MatTable<OutboxEntry>(OutboxViews.Title);
        Table.AddColumn(T("Beleg", "Document"), "3*", entry => MatTable.TwoLineCell(DocumentKinds.Find(entry.Kind)?.Name() ?? entry.Kind, OutboxViews.NameOf(entry)))
            .AddColumn(T("Kunde", "Customer"), "3*", entry => OutboxViews.WrappedCell(Outbox.DocumentOf(entry)?.Contact?.Name ?? "–", 2, isStrong: true))
            .AddColumn(T("Gespeichert", "Saved"), "108", entry => MatTable.TextCell(Formats.When(entry.ChangedAt)))
            .AddColumn(T("Zustand", "State"), "166", entry => BizCells.InCell(DocumentParts.Pill(DocumentService.LookOf(entry))))
            .AddColumn(T("Grund", "Reason"), "4*", entry => OutboxViews.WrappedCell(OutboxViews.ReasonOf(entry), 4));
        Table.SelectionChanged += (_, _) => UpdateActions();
        Table.ItemActivated += (_, entry) => OpenOrCompare(entry);
        RetryButton.Click += async (_, _) => await RunAsync(RetryButton, entry => Outbox.RetryAsync(entry.Id));
        OpenButton.Click += (_, _) => Open(Table.SelectedItem);
        CompareButton.Click += (_, _) => Compare(Table.SelectedItem);
        NewButton.Click += async (_, _) => await RunAsync(NewButton, async entry =>
        {
            OutboxViews.DemandNotTypedIn(entry, _holds);
            if (await Outbox.CreateAsNewAsync(entry.Id) is { } made && Outbox.EntryOf(made) is null or { IsWaiting: true })
            {
                // refused again the row says why
                Page!.Message.Show(OutboxViews.MadeNew, MatInfoSeverity.Success);
            }
        });
        DiscardButton.Click += async (_, _) => await RunAsync(DiscardButton, async entry =>
        {
            OutboxViews.DemandNotTypedIn(entry, _holds);
            _ = await OutboxViews.DiscardAsync(Ui.WindowOf(this), entry, _holds);
        });
        MatActionBar.SetSeparated(DiscardButton, true);
        _folderButton.Margin = new Avalonia.Thickness(MatTokens.Size.Space3, 0, 0, 0);
        _folderButton.Click += (_, _) =>
        {
            if (Outbox.Folder is { } folder)
            {
                Ui.OpenExternal(folder);
            }
        };
        _troubleRow = new DockPanel { IsVisible = false, Margin = new Avalonia.Thickness(0, 0, 0, MatTokens.Size.Space3), Children = { Ui.Docked(_folderButton, Dock.Right), Ui.Docked(SignInButton, Dock.Right), _trouble } };
        _trouble.Margin = default; // the row has it, so the buttons are as high as the sentence
        SignInButton.Margin = _folderButton.Margin;
        SignInButton.Click += (_, _) => Ui.MainOf(this)?.ShowConnection(ConnectionService.Current?.Id);
        Page = new MatPage(OutboxViews.Title) { Body = new DockPanel { Children = { Ui.Docked(_troubleRow, Dock.Top), Table } } };
        Page.SetFooter(new MatActionBar { Children = { RetryButton, OpenButton, CompareButton, NewButton, DiscardButton } });
        Content = Page;
        Ui.WhileShown(this, Subscribe, Unsubscribe, Look);
        UpdateActions();
    }

    internal MatPage Page { get; }

    internal MatTable<OutboxEntry> Table { get; }

    internal Button RetryButton { get; } = Ui.Button("refresh", T("Erneut senden", "Send again"), "MatButton.Primary");

    internal Button OpenButton { get; } = Ui.Button("edit", T("Öffnen", "Open"));

    internal Button CompareButton { get; } = Ui.Button("columns", T("Vergleichen", "Compare"));

    internal Button NewButton { get; } = OutboxViews.NewButton();

    /// <summary>To the connection, while this computer is not signed in there.</summary>
    internal Button SignInButton { get; } = Ui.Button("globe", T("Anmelden", "Sign in"));

    internal Button DiscardButton { get; } = Ui.Button("trash", T("Verwerfen", "Discard"), "MatButton.Danger");

    /// <summary>What is wrong with the files; null: nothing (tests).</summary>
    internal string? Trouble => _troubleRow.IsVisible ? _trouble.Text : null;

    internal bool IsLoading => _isBusy;

    public void TakeFocus(NavigationMethod method) => Table.FocusChosen(method);

    private void OpenOrCompare(OutboxEntry entry)
    {
        if (entry.State == OutboxState.Conflict)
        {
            Compare(entry);
        }
        else
        {
            Open(entry);
        }
    }

    private void Open(OutboxEntry? entry)
    {
        if (entry is { IsGone: false } && DocumentKinds.Find(entry.Kind) is not null)
        {
            Ui.MainOf(this)?.OpenRecord(entry.Kind, entry.RecordId);
        }
    }

    private void Compare(OutboxEntry? entry)
    {
        if (entry is { State: OutboxState.Conflict })
        {
            Ui.MainOf(this)?.ShowOutbox(entry.Id);
        }
    }

    private async Task RunAsync(Button button, Func<OutboxEntry, Task> action)
    {
        if (_isBusy || Table.SelectedItem is not { } entry)
        {
            return;
        }

        _isBusy = true;
        UpdateActions();
        try
        {
            await PageActions.RunAsync(Page, () => action(entry), button: button);
        }
        finally
        {
            _isBusy = false;
            Refresh();
        }
    }

    private void Refresh()
    {
        var entries = Outbox.Entries();
        Table.SetItems(entries, entry => entry.RecordId); // sent again it has another key and is the same document
        Page.Subtitle = Session.Company is { } company && entries.Count > 0 ? F("Diese Entwürfe sind noch nicht bei {0}.", "These drafts are not at {0} yet.", company.Name) : null;
        var isLost = _lost is { Count: > 0 } or { IsUnclear: true };
        var trouble = _lost is { Count: > 0 } lost ? F("{0}, melde dich neu an.", "{0}, sign in again.", OutboxViews.CountText(lost.Count))
            : isLost ? T("Hier liegen Entwürfe, die sich nicht lesen lassen, melde dich neu an.", "There are drafts here that can’t be read, sign in again.") : Outbox.Trouble;
        _troubleRow.IsVisible = trouble is not null;
        (SignInButton.IsVisible, _folderButton.IsVisible) = (isLost, !isLost); // the folder is the one of the open company
        if (trouble is not null)
        {
            _trouble.Show(trouble, InfoSeverity.Warning);
        }

        Table.EmptyText = trouble is null && _lost is not null ? T("Alles ist übertragen.", "Everything is transferred.") : "";

        UpdateActions();
    }

    private void UpdateActions()
    {
        var chosen = Table.SelectedItem;
        var isFree = !_isBusy && chosen is not null && !Outbox.IsOnTheWay(chosen);
        RetryButton.IsEnabled = isFree && chosen!.State != OutboxState.Conflict;
        OpenButton.IsEnabled = !_isBusy && chosen is { IsGone: false } && DocumentKinds.Find(chosen.Kind) is not null;
        CompareButton.IsEnabled = !_isBusy && chosen is { State: OutboxState.Conflict };
        NewButton.IsEnabled = isFree && chosen!.State is OutboxState.Conflict or OutboxState.Refused;
        DiscardButton.IsEnabled = isFree;
    }

    private void Subscribe()
    {
        Outbox.Changed += OnChanged;
        Session.Changed += OnChanged;
        SyncService.StatusChanged += OnChanged;
    }

    private void Unsubscribe()
    {
        Outbox.Changed -= OnChanged;
        Session.Changed -= OnChanged;
        SyncService.StatusChanged -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Look);

    private async void Look()
    {
        var counting = OutboxViews.CountWhileLostAsync();
        _lost = counting.IsCompleted ? counting.Result : _lost is { Count: > 0 } or { IsUnclear: true } ? _lost : null;
        Refresh();
        if (!counting.IsCompleted)
        {
            _lost = await counting;
            _lost = SyncService.Status.State == SyncState.Lost ? _lost : (0, false); // signed in again meanwhile
            Refresh();
        }
    }
}
