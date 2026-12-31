using Avalonia.Controls;
using Avalonia.Input;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// The frame of every list of records: the search and the choices on top, the table, and below it "Neu …", "Bearbeiten" and, away from them, "Löschen", the pager at the right. It reads the cache
/// and draws itself again when a record of its kind changes; the chosen row stays the chosen one. Without the server or the right the buttons that change something are off and a sentence says why.
/// </summary>
/// <typeparam name="T">The DTO of the records.</typeparam>
internal abstract class RecordListPage<T> : UserControl, ITakesFocus, IListsRecords
    where T : class
{
    private readonly string _writeRight;
    private readonly string _deleteRight;
    private readonly HoldWatch _holds;
    private bool _isQueued;
    private bool _isBusy;

    /// <param name="title">The title of the page.</param>
    /// <param name="list">Its list; the columns, the choices and the order are the page's to add.</param>
    /// <param name="newText">The button for a new record ("Neuer Kontakt").</param>
    /// <param name="writeRight">The right it needs.</param>
    /// <param name="deleteRight">The right "Löschen" needs.</param>
    protected RecordListPage(string title, MatEntryList<T> list, string newText, string writeRight, string deleteRight)
    {
        (_writeRight, _deleteRight, List) = (writeRight, deleteRight, list);
        Page = new MatPage(title);
        NewButton = Ui.Button("plus", newText, "MatButton.Primary");
        NewButton.Click += (_, _) => Open(null);
        EditButton.Click += (_, _) => OpenChosen();
        DeleteButton.Click += async (_, _) => await DeleteChosenAsync();
        list.Table.ItemActivated += (_, _) => OpenChosen();
        list.Table.SelectionChanged += (_, _) => UpdateActions();
        NewWindow.OfferFor(this, list.Table, SubjectOf);
        MatActionBar.SetSeparated(DeleteButton, true);
        Note = new OfflineNote(writeRight);
        Page.SetToolbar(list.Toolbar);
        Page.Body = new DockPanel { Children = { Ui.Docked(Note, Dock.Top), list.Table } };
        Page.SetFooter(new MatActionBar { Children = { NewButton, EditButton, DeleteButton } }, list.Pager);
        Content = Page;
        _holds = new HoldWatch(this, UpdateActions);
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
    }

    internal MatPage Page { get; }

    internal MatEntryList<T> List { get; }

    internal OfflineNote Note { get; }

    internal Button NewButton { get; }

    internal Button EditButton { get; } = Ui.Button("edit", CoreLanguage.T("Bearbeiten", "Edit"));

    internal Button DeleteButton { get; } = Ui.Button("trash", CoreLanguage.T("Löschen", "Delete"), "MatButton.Danger");

    public PageSubject? ChosenWithKeyboard => NewWindow.ChosenWithKeyboard(List.Table, SubjectOf);

    /// <summary>What a window of its own is opened for.</summary>
    protected abstract PageSubject SubjectOf(T record);

    /// <summary>The keyboard goes on at the chosen row.</summary>
    public void TakeFocus(NavigationMethod method) => List.Table.FocusChosen(method);

    /// <summary>What the empty table says when the company has none of these records.</summary>
    protected abstract string EmptyText { get; }

    /// <summary>Opens the form of a record; null: of a new one.</summary>
    protected abstract void Open(T? record);

    /// <summary>The question before a record is deleted.</summary>
    protected abstract (string Title, string Message) QuestionBeforeDeleting(T record);

    /// <summary>Deletes it; the sentence the page says afterwards.</summary>
    protected abstract Task<string> DeleteAsync(T record, WriteAttempt attempt);

    /// <summary>The row that is chosen when the list is seen again: the record a form saved.</summary>
    protected void Choose(Guid id) => List.ChosenKey = id;

    /// <summary>Reads the cache again.</summary>
    protected virtual void Refresh()
    {
        List.Refresh();
        UpdateActions();
    }

    private void OpenChosen()
    {
        if (List.Table.SelectedItem is { } record)
        {
            Open(record);
        }
    }

    private async Task DeleteChosenAsync()
    {
        if (_isBusy || List.Table.SelectedItem is not { } record)
        {
            return;
        }

        if (_holds.IsHeld(SubjectOf(record)))
        {
            Page.Message.Show(HoldWatch.Reason, MatInfoSeverity.Info);
            return;
        }

        _isBusy = true;
        try
        {
            var (title, message) = QuestionBeforeDeleting(record);
            if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), title, message, CoreLanguage.T("Löschen", "Delete"), isDestructive: true))
            {
                if (_holds.IsHeld(SubjectOf(record))) // opened there while the question stood
                {
                    Page.Message.Show(HoldWatch.Reason, MatInfoSeverity.Info);
                    return;
                }

                var said = "";
                if (await PageActions.RunAsync(Page, async () => said = await DeleteAsync(record, new WriteAttempt()), button: DeleteButton))
                {
                    Page.Message.Show(said, MatInfoSeverity.Success);
                }
            }
        }
        finally
        {
            _isBusy = false;
            UpdateActions();
        }
    }

    /// <summary>There is nothing yet, or nothing that fits the search; while the records are still on their way nobody can say so.</summary>
    private void ShowEmptyText() => List.Table.EmptyText = Cache.All<T>().Count > 0 ? CoreLanguage.T("Nichts gefunden", "Nothing found")
        : SyncService.Status is { IsFilling: true } or { State: SyncState.Syncing, LastSync: null } ? CoreLanguage.T("Wird geladen …", "Loading …") : EmptyText;

    private void UpdateActions()
    {
        ShowEmptyText();
        var isChosen = List.Table.SelectedItem is not null;
        var isHeld = List.Table.SelectedItem is { } record && _holds.IsHeld(SubjectOf(record));
        NewButton.IsEnabled = WriteAccess.Has(_writeRight);
        EditButton.IsEnabled = isChosen;
        DeleteButton.IsEnabled = isChosen && !isHeld && !_isBusy && WriteAccess.Has(_deleteRight);
        ToolTip.SetShowOnDisabled(DeleteButton, true);
        ToolTip.SetTip(DeleteButton, isHeld ? HoldWatch.Reason : null);
    }

    private void Subscribe()
    {
        Cache.Changed += OnCacheChanged;
        Session.Changed += OnStateChanged;
        SyncService.StatusChanged += OnStateChanged;
        Lookups.Changed += OnLookupsChanged;
    }

    private void Unsubscribe()
    {
        Cache.Changed -= OnCacheChanged;
        Session.Changed -= OnStateChanged;
        SyncService.StatusChanged -= OnStateChanged;
        Lookups.Changed -= OnLookupsChanged;
    }

    /// <summary>Hundreds of changes while the cache is being filled become one new drawing.</summary>
    private void OnCacheChanged(object? sender, CacheChangedEventArgs e)
    {
        if (e.Affects<T>() && !_isQueued)
        {
            _isQueued = true;
            Ui.Post(() =>
            {
                _isQueued = false;
                Refresh();
            });
        }
    }

    private void OnStateChanged(object? sender, EventArgs e) => Ui.Post(UpdateActions);

    private void OnLookupsChanged(object? sender, EventArgs e) => Ui.Post(Refresh);
}
