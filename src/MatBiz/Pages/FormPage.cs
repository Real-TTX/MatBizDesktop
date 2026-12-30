using Avalonia.Controls;
using Avalonia.Input;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>A page that holds what a person typed and nobody saved: the window asks before it leaves it, and never closes it by itself.</summary>
internal interface IKeepsInput
{
    /// <summary>Something is typed that is saved nowhere.</summary>
    bool HasUnsavedInput { get; }
}

/// <summary>A page that knows where the keyboard goes on when it takes the place of a page that had it.</summary>
internal interface ITakesFocus
{
    void TakeFocus(NavigationMethod method);
}

/// <summary>
/// The frame of every form that saves something at the server: "Speichern", "Zurück", "Im Browser öffnen" and, away from them, "Löschen"; the error at its field, the bar for a record somebody else
/// changed, the sentence that says why nothing can be saved. It belongs to the company that was open when it was made. What a person typed stays until they save it or say that it may go, also when
/// the company changes or the connection is lost meanwhile. A record that is open in another window already can only be read here until that one lets it go (<see cref="Subject"/>).
/// <para>A form registers its fields with <see cref="Fields"/> and its inputs with <see cref="Input{T}"/>, calls <see cref="Show"/> once in its constructor and <see cref="MarkClean"/> whenever it
/// was filled. The form of a record of the cache is a <see cref="RecordForm{T}"/>; this one alone is the frame for a part of a record (an address, a price).</para>
/// </summary>
internal abstract class FormPage : UserControl, IKeepsInput, ITakesFocus, IShowsRecord
{
    private readonly string _writeRight;
    private readonly string? _deleteRight;
    private readonly (Guid? Connection, Guid? Company) _home = Here;
    private readonly string _company = Session.Company?.Name ?? "";
    private readonly List<(Control Control, Func<string?> Shown)> _inputs = [];
    private readonly OfflineNote _note;
    private readonly MatActionBar _footer;
    private readonly HashSet<Control> _held = []; // inputs that can only be read because of another window
    private SideWindows? _windows;
    private bool _wasHeld;
    private bool _isLast; // "Zurück" closes the window
    private List<Button> _further = [];
    private string[] _clean = [];
    private bool _isQueued;
    private TaskCompletionSource? _busy; // ends when what is on its way is through

    /// <param name="writeRight">The right "Speichern" needs.</param>
    /// <param name="deleteRight">The right "Löschen" needs; null: the form deletes nothing.</param>
    protected FormPage(string writeRight, string? deleteRight = null)
    {
        (_writeRight, _deleteRight) = (writeRight, deleteRight);
        _note = new OfflineNote(writeRight, () => IsForeign ? ForeignText : IsHeldElsewhere ? HeldText : ReasonNotToSave, () => CanWait ? WaitingText : null);
        SaveButton.Click += async (_, _) => await SaveNowAsync();
        BackButton.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        DeleteButton.Click += async (_, _) => await RunDeleteAsync();
        BrowserButton.Click += (_, _) =>
        {
            if (WebUrl is { } address)
            {
                Ui.OpenExternal(address);
            }
        };
        _footer = MatPage.FormActions(SaveButton, BackButton, deleteRight is null ? null : DeleteButton, BrowserButton);
        Page.SetFooter(_footer);
        KeyDown += (_, e) =>
        {
            if (!e.Handled && e.Key == Key.S && e.KeyModifiers == Ui.CommandKey.Modifier && SaveButton is { IsEffectivelyEnabled: true, IsVisible: true })
            {
                e.Handled = true;
                _ = SaveNowAsync();
            }
        };
        HeldButton.Click += (_, _) =>
        {
            if (Subject is { } subject && HeldBy is { } window)
            {
                window.ShowHeld(subject);
            }
        };
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
    }

    public bool HasUnsavedInput => !Signature().SequenceEqual(_clean);

    /// <summary>Something of the page is still on its way (the pictures and the tests wait for it).</summary>
    internal virtual bool IsLoading => _isBusy;

    internal MatPage Page { get; } = new("");

    internal MatFormFields Fields { get; } = new();

    internal ConflictBar Conflict { get; } = new();

    internal Button SaveButton { get; } = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");

    internal Button BackButton { get; } = Ui.Button("back", T("Zurück", "Back"));

    internal Button BrowserButton { get; } = Ui.Button("external", T("Im Browser öffnen", "Open in the browser"));

    internal Button DeleteButton { get; } = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");

    /// <summary>To the window that has the record open already.</summary>
    internal Button HeldButton { get; } = new() { Content = T("Zum Fenster", "Go to the window"), IsVisible = false, Margin = new Avalonia.Thickness(MatTokens.Size.Space3, 0, 0, 12) };

    /// <summary>Why nothing can be saved; null: it can (tests).</summary>
    internal string? Note => _note.Text;

    /// <summary>The record this page changes, itself or a part of it; null: none that exists yet.</summary>
    public virtual PageSubject? Subject => null;

    /// <summary>The form of a record can stand in a window of its own, the page of a part of it goes with that.</summary>
    public virtual bool IsWholeRecord => false;

    /// <summary>Another window has the record open and may change it; this one shows it to read.</summary>
    internal bool IsHeldElsewhere => HeldBy is not null;

    private PageWindow? HeldBy => Ui.MainOf(this) is { } window ? window.Main.Sides.HolderOf(Subject, window) : null;

    private static string HeldText => T("Das ist schon in einem anderen Fenster offen, hier kannst du es nur lesen.", "This is already open in another window, here you can only read it.");

    /// <summary>The one thing this form does, however often it is sent.</summary>
    protected WriteAttempt Attempt { get; } = new();

    /// <summary>The record is there: only then it has a page in the browser and can be deleted.</summary>
    protected abstract bool IsThere { get; }

    /// <summary>The page of the server that shows the same; null: it has none.</summary>
    protected virtual string? WebUrl => null;

    /// <summary>A reason of the record itself not to save it (it is locked); null: there is none.</summary>
    protected virtual string? ReasonNotToSave => null;

    /// <summary>What is saved here can wait on this computer while the server is away (<see cref="Outbox"/>).</summary>
    protected virtual bool CanWait => false;

    /// <summary>What the page says then; empty: nothing, something else says it.</summary>
    protected virtual string WaitingText => OfflineNote.DraftsWait;

    /// <summary>"Löschen" is possible now.</summary>
    protected virtual bool CanDelete => _deleteRight is { } right && WriteAccess.Has(right);

    /// <summary>
    /// The fields can only be read while they are on their way. For a form that begins anew afterwards or goes on to the next record: what somebody typed meanwhile would belong to neither of the two.
    /// </summary>
    protected virtual bool HoldsInput => false;

    /// <summary>The open company is the one this form was made in.</summary>
    protected bool IsAtHome => !IsForeign;

    private static (Guid? Connection, Guid? Company) Here => (Session.ConnectionId, Session.Company?.Id);

    private bool IsForeign => Here != _home;

    private string ForeignText => Session.Company is null
        ? T("Ohne Verbindung zum Server lässt sich nichts speichern, deine Eingaben bleiben hier stehen.", "Nothing can be saved without a connection to the server, your input stays here.")
        : F("Das gehört zu {0}, wechsle zum Speichern dorthin.", "This belongs to {0}, switch there to save it.", _company);

    /// <summary>The first choice of a new record while the server does not say what the company set: it fills it in when it saves.</summary>
    protected static string CompanyDefault => T("Vorgabe der Firma", "Company default");

    /// <summary>The keyboard goes on at the first input.</summary>
    public virtual void TakeFocus(NavigationMethod method) =>
        _inputs.Select(input => input.Control).FirstOrDefault(control => control is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true })?.Focus(method);

    /// <summary>Asks whether what was typed may go.</summary>
    internal static Task<bool> AskToDiscardAsync(Window? owner) => ConfirmDialog.AskAsync(owner, T("Änderungen verwerfen?", "Discard changes?"),
        T("Was du eingegeben hast, ist noch nicht gespeichert.", "What you entered has not been saved yet."), T("Verwerfen", "Discard"), isDestructive: true);

    /// <summary>The record can be changed now: also the lists inside the form ask this.</summary>
    protected bool CanChange => IsAtHome && !IsHeldElsewhere && ReasonNotToSave is null && (WriteAccess.Has(_writeRight) || CanWait);

    /// <summary>
    /// The question for the parts of the record (<see cref="PartList{T}"/>), asked only in the company the form belongs to: in another one the answer counts as outdated, and what is shown stays.
    /// </summary>
    protected Func<CancellationToken, Task<ServerAnswer<TParts>>> AtHome<TParts>(Func<CancellationToken, Task<ServerAnswer<TParts>>> ask)
        where TParts : class => ct => IsAtHome ? ask(ct) : Task.FromResult(new ServerAnswer<TParts>(AnswerState.Outdated));

    /// <summary>Puts the content of the form below the bars.</summary>
    protected void Show(Control content)
    {
        SaveButton.IsDefault = true;
        Page.Body = new DockPanel { Children = { Ui.Docked(Conflict, Dock.Top), Ui.Docked(new DockPanel { Children = { Ui.Docked(HeldButton, Dock.Right), _note } }, Dock.Top), content } };
        Content = Page;
    }

    /// <summary>The fields below each other: the content of a form without tabs, or of one tab.</summary>
    protected static ScrollViewer Rows(params Control[] rows)
    {
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.AddRange(rows);
        return MatPage.FormBody(stack);
    }

    /// <summary>Sends what is typed; the answer is kept for <see cref="OnSaved"/>. Whatever it throws is shown at its place.</summary>
    protected abstract Task SaveAsync();

    /// <summary>
    /// Waits for the answers of the server that still change what is typed (what a customer or an item brings): they belong to what is saved. "Speichern" runs already, so nothing else begins
    /// meanwhile. False: one of them needs the person first, the page says why, and nothing is saved.
    /// </summary>
    protected virtual Task<bool> SettleInputAsync() => Task.FromResult(true);

    /// <summary>The server has it. <paramref name="isUntouched"/>: nothing was typed while it was on its way, so the form can be filled with the answer.</summary>
    protected abstract void OnSaved(bool isUntouched);

    /// <summary>"Neu laden": the form shows the record as it is now, the input goes. A part of a record that cannot be shown again goes back to the list, which has it.</summary>
    protected virtual Task ReloadAsync(ConflictException conflict)
    {
        MarkClean();
        Ui.MainOf(this)?.GoBack();
        return Task.CompletedTask;
    }

    /// <summary>What the page shows a part of has that part no more: back to its list, unless the person went on already.</summary>
    protected void BackFromGone() => Ui.Post(() =>
    {
        if (Ui.MainOf(this) is { } window && window.CurrentPage == this && !HasUnsavedInput)
        {
            window.GoBack();
        }
    });

    /// <summary>Asks and deletes; true when the record is gone and the form can go too.</summary>
    protected virtual Task<bool> DeleteAsync() => Task.FromResult(false);

    /// <summary>Records changed. A form that holds no input shows them; one that does keeps what stands there, the server says at saving that it is an old state.</summary>
    protected virtual void OnRecordsChanged()
    {
    }

    /// <summary>Other value lists or fields came.</summary>
    protected virtual void OnLookupsChanged()
    {
    }

    /// <summary>An input whose content counts as typed: a text, a choice, a switch, a date.</summary>
    protected T Input<T>(T control)
        where T : Control
    {
        Func<string?> shown = (Control)control switch
        {
            TextBox box => () => box.Text,
            ComboBox choice => () => ChoiceBox.KeyOf(choice),
            Avalonia.Controls.Primitives.ToggleButton toggle => () => toggle.IsChecked == true ? "1" : "0",
            CalendarDatePicker date => () => DateInput.ShownIn(date),
            CustomFieldsPanel fields => () => fields.Signature,
            RecordPicker picker => () => $"{picker.ChosenId}\u001e{picker.Text}",
            _ => throw new ArgumentException($"A {control.GetType().Name} is no input this form can compare.", nameof(control)),
        };
        return Input(control, shown);
    }

    /// <summary>The same for something that is no field: what a person changed in it is told by <paramref name="shown"/> (the order of the lines of a document).</summary>
    protected T Input<T>(T control, Func<string?> shown)
        where T : Control
    {
        _inputs.Add((control, shown));
        return control;
    }

    /// <summary>What stands in the inputs now is what is stored.</summary>
    protected void MarkClean() => _clean = Signature();

    /// <summary>The same for one input alone: what stands in the others is still unsaved.</summary>
    protected void MarkClean(Control input)
    {
        if (_inputs.FindIndex(known => known.Control == input) is >= 0 and var at && at < _clean.Length)
        {
            _clean[at] = _inputs[at].Shown() ?? "";
        }
    }

    /// <summary>What stands in an input is another one than what is stored.</summary>
    protected bool IsUnsaved(Control input) => _inputs.FindIndex(known => known.Control == input) is >= 0 and var at && (at >= _clean.Length || _clean[at] != (_inputs[at].Shown() ?? ""));

    /// <summary>The number in a text box; null for an empty one.</summary>
    /// <exception cref="BusinessException">It is none.</exception>
    protected static decimal? NumberIn(TextBox box, string field) => string.IsNullOrWhiteSpace(box.Text) ? null
        : Formats.ReadNumber(box.Text) ?? throw new BusinessException(T("Das ist keine Zahl.", "This is not a number."), field);

    /// <summary>The text of a box; null for an empty one.</summary>
    protected static string? TextIn(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();

    /// <summary>Switches the buttons to what is possible now.</summary>
    protected virtual void Refresh()
    {
        SaveButton.IsEnabled = !_isBusy && CanChange;
        BrowserButton.IsVisible = IsThere && WebUrl is not null;
        BrowserButton.IsEnabled = IsAtHome;
        DeleteButton.IsVisible = IsThere;
        DeleteButton.IsEnabled = !_isBusy && IsAtHome && !IsHeldElsewhere && CanDelete;
        ToolTip.SetShowOnDisabled(DeleteButton, true);
        ToolTip.SetTip(DeleteButton, _deleteRight is { } needed && IsAtHome && !CanDelete && !Session.Can(needed) ? WriteAccess.NoRight : null);
        if (Ui.MainOf(this) is { } window && _isLast != (window is SideWindow { CanGoBack: false }))
        {
            _isLast = !_isLast;
            BackButton.Content = _isLast ? new IconLabel { Icon = "x", Text = T("Schließen", "Close") } : new IconLabel { Icon = "back", Text = T("Zurück", "Back") };
        }

        HeldButton.IsVisible = IsHeldElsewhere && IsAtHome;
        HoldInputs(HeldButton.IsVisible);
        _note.Refresh();
    }

    /// <summary>What can be typed in can only be read while another window has the record, whatever the form itself just switched on. The lists of a form ask <see cref="CanChange"/>.</summary>
    private void HoldInputs(bool isHeld)
    {
        foreach (var (control, _) in _inputs)
        {
            if (isHeld && control is TextBox { IsReadOnly: false } or ComboBox { IsEnabled: true } or CalendarDatePicker { IsEnabled: true } or RecordPicker { IsEnabled: true } or CustomFieldsPanel { IsEnabled: true } or Avalonia.Controls.Primitives.ToggleButton { IsEnabled: true })
            {
                _held.Add(control);
                Switch(control, false);
            }
            else if (!isHeld && _held.Remove(control))
            {
                Switch(control, true);
            }
        }

        static void Switch(Control control, bool isOn)
        {
            if (control is TextBox box)
            {
                box.IsReadOnly = !isOn;
            }
            else
            {
                control.IsEnabled = isOn;
            }
        }
    }

    /// <summary>Another window took the record, or let it go: the form shows it as it is now.</summary>
    protected virtual void OnHoldChanged()
    {
    }

    private void FollowHold()
    {
        if (IsHeldElsewhere != _wasHeld)
        {
            _wasHeld = !_wasHeld;
            Refresh(); // first: what the form fills in decides by itself what can be changed then
            OnHoldChanged();
        }

        Refresh();
    }

    private string[] Signature() => [.. _inputs.Select(input => input.Shown() ?? "")];

    /// <summary>Saves as "Speichern" does; true when the server has it. A form does this too before it leaves for a page that needs what was typed (a line of a document).</summary>
    protected async Task<bool> SaveNowAsync()
    {
        if (_isBusy || IsHeldElsewhere)
        {
            return false;
        }

        _isBusy = true;
        var (sent, isSaved) = (Array.Empty<string>(), false);
        try
        {
            if (await SettleInputAsync())
            {
                sent = Signature(); // from here on something typed is typed meanwhile
                isSaved = await PageActions.RunAsync(Page, HoldsInput ? SaveHeldAsync : SaveAsync, fields: Fields, button: SaveButton, conflict: Conflict, reload: ReloadAsync);
            }
        }
        finally
        {
            _isBusy = false;
        }

        if (isSaved)
        {
            var isUntouched = Signature().SequenceEqual(sent);
            _clean = sent;
            OnSaved(isUntouched);
        }

        FollowRecords(); // what came while it was on its way
        Refresh();
        return isSaved;
    }

    /// <summary>Saves while nothing can be typed. The fields are free again before an error is shown at one of them.</summary>
    private async Task SaveHeldAsync()
    {
        var held = _inputs.Select(input => input.Control).Where(control => control switch
        {
            TextBox box => !box.IsReadOnly, // it keeps the keyboard
            ComboBox or CalendarDatePicker or RecordPicker or Avalonia.Controls.Primitives.ToggleButton => control.IsEnabled,
            _ => false,
        }).ToList();
        var focused = held.FirstOrDefault(control => control is not TextBox && control.IsKeyboardFocusWithin);
        var how = focused?.FocusWithin();
        Hold(true);
        try
        {
            await SaveAsync();
        }
        finally
        {
            Hold(false);
            Ui.GiveFocusBack(focused, how);
        }

        void Hold(bool isHeld)
        {
            foreach (var control in held)
            {
                if (control is TextBox box)
                {
                    box.IsReadOnly = isHeld;
                }
                else
                {
                    control.IsEnabled = !isHeld;
                }
            }
        }
    }

    /// <summary>
    /// Does something else than saving with the record, as "Speichern" does it: one at a time, an error at its place, a conflict in the bar. False: it was not done. It sends nothing that is typed, so
    /// a form with input saves that first (<see cref="SaveNowAsync"/>).
    /// </summary>
    protected async Task<bool> RunAsync(Button? button, Func<Task> work, string? success = null)
    {
        if (_isBusy)
        {
            return false;
        }

        _isBusy = true;
        Refresh();
        bool isDone;
        try
        {
            isDone = await PageActions.RunAsync(Page, work, success, button: button, conflict: Conflict, reload: ReloadAsync);
        }
        finally
        {
            _isBusy = false;
        }

        FollowRecords();
        Refresh();
        return isDone;
    }

    /// <summary>
    /// Further buttons of the form: the <paramref name="actions"/> stand between "Speichern" and "Zurück", the <paramref name="late"/> ones after them, and what takes something back
    /// (<paramref name="dangerous"/>) stands away from all of them beside "Löschen". Called again they take the place of the ones before.
    /// </summary>
    protected void SetFurtherButtons(IReadOnlyList<Button> actions, IReadOnlyList<Button> late, IReadOnlyList<Button> dangerous)
    {
        List<Button> all = [.. actions, .. late, .. dangerous];
        if (all.SequenceEqual(_further))
        {
            return;
        }

        _footer.Children.RemoveAll(_further);
        _further = all;
        _footer.Children.InsertRange(_footer.Children.IndexOf(BackButton), actions);
        _footer.Children.InsertRange(_footer.Children.IndexOf(BrowserButton), late);
        foreach (var button in dangerous)
        {
            MatActionBar.SetSeparated(button, button == dangerous[0]);
        }

        _footer.Children.InsertRange(_footer.Children.IndexOf(BrowserButton) + 1, dangerous);
    }

    /// <summary>Something is being saved or done.</summary>
    protected bool IsBusy => _isBusy;

    /// <summary>Whether the frame does something; what waits for its end goes on (<see cref="IdleAsync"/>).</summary>
    private bool _isBusy
    {
        get => _busy is not null;
        set
        {
            var before = _busy;
            _busy = value ? before ?? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            if (!value)
            {
                before?.SetResult();
            }
        }
    }

    /// <summary>What is on its way is through. For something that comes by itself (a scan) and must not get lost because "Speichern" runs.</summary>
    protected async Task IdleAsync()
    {
        while (_busy is { } busy)
        {
            await busy.Task;
        }
    }

    /// <summary>The inputs can be typed in, or only be read (a document that is final): a text can still be copied then.</summary>
    protected void SetReadOnly(bool isReadOnly, params ReadOnlySpan<Control> except)
    {
        foreach (var (control, _) in _inputs)
        {
            if (except.Contains(control))
            {
                continue;
            }

            _held.Remove(control); // from now on the form decides

            if (control is TextBox box)
            {
                box.IsReadOnly = isReadOnly;
            }
            else
            {
                control.IsEnabled = !isReadOnly;
            }
        }
    }

    private async Task RunDeleteAsync()
    {
        if (_isBusy || IsHeldElsewhere)
        {
            return;
        }

        _isBusy = true;
        var isGone = false;
        try
        {
            isGone = await DeleteAsync();
        }
        finally
        {
            _isBusy = false;
        }

        Refresh();
        if (isGone)
        {
            MarkClean(); // there is nothing left to save it to
            Ui.MainOf(this)?.GoBack();
        }
    }

    private void Subscribe()
    {
        Session.Changed += OnStateChanged;
        SyncService.StatusChanged += OnStateChanged;
        Cache.Changed += OnCacheChanged;
        Lookups.Changed += OnListsChanged;
        _windows = Ui.MainOf(this)?.Main.Sides;
        if (_windows is not null)
        {
            _windows.HoldersChanged += OnHoldersChanged;
        }

        FollowHold();
        FollowRecords(); // what changed while another page was open
    }

    private void Unsubscribe()
    {
        Session.Changed -= OnStateChanged;
        SyncService.StatusChanged -= OnStateChanged;
        Cache.Changed -= OnCacheChanged;
        Lookups.Changed -= OnListsChanged;
        if (_windows is not null)
        {
            _windows.HoldersChanged -= OnHoldersChanged;
            _windows = null;
        }
    }

    private void OnHoldersChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (_windows is not null)
        {
            FollowHold();
        }
    });

    private void OnStateChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    /// <summary>Hundreds of changes while the cache is being filled become one look at it.</summary>
    private void OnCacheChanged(object? sender, CacheChangedEventArgs e)
    {
        if (_isQueued)
        {
            return;
        }

        _isQueued = true;
        Ui.Post(() =>
        {
            _isQueued = false;
            FollowRecords();
        });
    }

    private void FollowRecords()
    {
        if (IsAtHome && !_isBusy)
        {
            OnRecordsChanged();
            Refresh();
        }
    }

    private void OnListsChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (IsAtHome && !_isBusy && !HasUnsavedInput)
        {
            OnLookupsChanged();
        }

        Refresh(); // what the company set may show or hide a field
    });
}
