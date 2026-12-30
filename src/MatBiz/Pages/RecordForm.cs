using Avalonia.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// The form of a record of the cache (<see cref="FormPage"/> is its frame): it fills itself, stays open after saving with the answer of the server, shows what changed there while nothing is typed
/// (also without a new revision: a right or a setting shows a field it hid before), and after a conflict the newer state when the person asks for it. A form calls <see cref="Load"/> at the end of its constructor.
/// </summary>
/// <typeparam name="T">The DTO of the record.</typeparam>
internal abstract class RecordForm<T> : FormPage
    where T : class
{
    private readonly Panel _body = new();
    private MatEmptyState? _missing;
    private Guid? _id;

    protected RecordForm(string writeRight, string deleteRight)
        : base(writeRight, deleteRight)
    {
    }

    /// <summary>A record was saved: a list chooses it when the person comes back.</summary>
    public Action<Guid>? Saved { get; set; }

    /// <summary>The record as the server had it when the form was filled; null: a new one, or one that is not here.</summary>
    protected T? Record { get; private set; }

    protected override bool IsThere => Record is not null;

    /// <summary>The kind of the record.</summary>
    protected abstract string RecordType { get; }

    public sealed override PageSubject? Subject => _id is { } id ? new PageSubject(RecordType, id) : null;

    public sealed override bool IsWholeRecord => true;

    /// <summary>The id of the record; null: a new one that nobody saved yet.</summary>
    protected Guid? RecordId => _id;

    /// <summary>The record is a new one that nobody saved yet.</summary>
    protected bool IsNew => _id is null;

    /// <summary>What the form says when the record is not in the cache ("Dieser Kontakt ist nicht hier").</summary>
    protected abstract string MissingText { get; }

    /// <summary>The sentence below it.</summary>
    protected virtual string MissingReason => CoreLanguage.T("Gelöscht, oder noch nicht auf diesem Computer.", "Deleted, or not on this computer yet.");

    /// <summary>A button below that sentence; null: none.</summary>
    protected virtual Button? MissingAction => null;

    protected abstract (Guid Id, long Revision) StateOf(T record);

    protected abstract T? Find(Guid id);

    /// <summary>Title and inputs from the record; null: from an empty one.</summary>
    protected abstract void Fill(T? record);

    /// <summary>Reads the inputs and sends them. <paramref name="id"/> null makes a new record.</summary>
    protected abstract Task<T> SendAsync(Guid? id, long revision);

    protected abstract (string Title, string Message) QuestionBeforeDeleting(T record);

    /// <summary>Deletes it. Null: it is gone; a record: the server kept it, and <paramref name="said"/> tells the person why.</summary>
    protected abstract Task<T?> DeleteAsync(T record, WriteAttempt attempt, Action<string> said);

    /// <summary>Shows the record of <paramref name="id"/>, or an empty form.</summary>
    protected void Load(Guid? id, Control content)
    {
        _id = id;
        _body.Children.Add(content);
        Show(_body);
        Take(id is { } known ? Find(known) : null);
    }

    protected sealed override async Task SaveAsync()
    {
        var state = Record is { } record ? StateOf(record) : default;
        Record = await SendAsync(_id, state.Revision);
        _id = StateOf(Record).Id;
        Ui.MainOf(this)?.Main.Sides.FollowHolders(); // a new record is one now that another window can open
    }

    protected sealed override void OnSaved(bool isUntouched)
    {
        if (isUntouched)
        {
            Take(Record);
        }

        SaySaved();
        Saved?.Invoke(_id!.Value);
    }

    /// <summary>What the page says once the server has it.</summary>
    protected virtual void SaySaved() => Page.Message.Show(CoreLanguage.T("Gespeichert.", "Saved."), MatInfoSeverity.Success);

    protected sealed override Task ReloadAsync(ConflictException conflict)
    {
        if ((conflict.Current as T ?? (_id is { } id ? Find(id) : null)) is { } now)
        {
            Fields.Clear();
            _id = StateOf(now).Id; // a new record whose first try did arrive: from now on it is this one that is changed
            Attempt.StartAnew();
            Take(now);
        }

        return Task.CompletedTask;
    }

    protected sealed override void OnRecordsChanged()
    {
        if (_id is not { } id)
        {
            return;
        }

        var now = Find(id);
        if (HasUnsavedInput)
        {
            FollowBehindInput(now);
            return;
        }

        if (now is null != Record is null || (now is not null && IsNews(now, Record!)))
        {
            Take(now);
        }
    }

    /// <summary>Records changed while somebody types: the input stays, and what is no input may follow.</summary>
    /// <param name="now">The record as it is now; null: it is gone.</param>
    protected virtual void FollowBehindInput(T? now)
    {
    }

    /// <summary>
    /// The record is another one by something this form did itself, while somebody typed in it: what is typed stays and is saved onto the new state, not refused for the old one. The form writes what it
    /// shows of the change itself.
    /// </summary>
    protected void Renew(T record)
    {
        Record = record;
        Refresh();
    }

    /// <summary>Shows the record of the cache once more, or an empty form anew: what the form said while it waited for the server is another thing now.</summary>
    protected void ShowAgain() => Take(_id is { } id ? Find(id) : null);

    protected sealed override void OnHoldChanged()
    {
        if (!HasUnsavedInput)
        {
            ShowAgain();
        }
    }

    protected override void OnLookupsChanged() => Take(_id is { } id ? Find(id) ?? Record : null);

    protected sealed override async Task<bool> DeleteAsync()
    {
        if (Record is not { } record)
        {
            return false;
        }

        var (title, message) = QuestionBeforeDeleting(record);
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), title, message, CoreLanguage.T("Löschen", "Delete"), isDestructive: true))
        {
            return false;
        }

        T? kept = null;
        var why = "";
        if (!await PageActions.RunAsync(Page, async () => kept = await DeleteAsync(record, new WriteAttempt(), said => why = said), button: DeleteButton, conflict: Conflict, reload: ReloadAsync))
        {
            return false;
        }

        if (kept is null)
        {
            return true;
        }

        Take(kept);
        Page.Message.Show(why, MatInfoSeverity.Info);
        return false;
    }

    private bool IsNews(T now, T shown)
    {
        var (revision, seen) = (StateOf(now).Revision, StateOf(shown).Revision);
        return revision > seen || (revision == seen && !Cache.IsSame(now, shown));
    }

    private void Take(T? record)
    {
        Record = record;
        var isMissing = record is null && _id is not null;
        if (_missing is not null)
        {
            _body.Children.Remove(_missing);
            _missing = null;
        }

        if (isMissing)
        {
            _missing = new MatEmptyState("search", MissingText, MissingReason, MissingAction);
            _body.Children.Add(_missing);
        }

        _body.Children[0].IsVisible = SaveButton.IsVisible = !isMissing;

        Fill(record);
        MarkClean();
        Refresh();
    }
}
