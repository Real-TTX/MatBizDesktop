using Avalonia.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Pages;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// The parts of a record that have a path of their own at the server (the addresses, people and notes of a contact, the prices of an item) as a table inside its form. They are read online, each
/// time the table is shown and whenever something changed. A new one and a change get a form page of their own, and removing one asks and is done at once. Without the server it keeps what it had
/// and says so in one sentence.
/// </summary>
/// <typeparam name="T">The DTO of a part.</typeparam>
internal sealed class PartList<T> : UserControl
    where T : class
{
    private readonly Func<CancellationToken, Task<ServerAnswer<List<T>>>> _load;
    private readonly Func<T, object> _keyOf;
    private readonly Func<bool> _canChange;
    private readonly FreshAnswer _answer;
    private readonly TextBlock _note = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false, Margin = new Avalonia.Thickness(0, 0, 0, MatTokens.Size.Space2) }.Themed("MatText.Muted");
    private readonly MatActionBar _actions = new() { Margin = new Avalonia.Thickness(0, MatTokens.Size.Space3, 0, 0) };
    private string _offlineNote = "";
    private string _emptyText = "";
    private bool _isBusy;
    private bool _isAnswered; // what is shown came from the server: only that can be changed, a form filled with less would write over the rest
    private bool _newNeedsList;

    /// <param name="name">What a screen reader calls the table.</param>
    /// <param name="load">Asks the server for all of them.</param>
    /// <param name="keyOf">What tells one from another.</param>
    /// <param name="canChange">Something can be changed now (the right, the server, the record itself).</param>
    public PartList(string name, Func<CancellationToken, Task<ServerAnswer<List<T>>>> load, Func<T, object> keyOf, Func<bool> canChange)
    {
        (_load, _keyOf, _canChange) = (load, keyOf, canChange);
        Table = new MatTable<T>(name) { MinHeight = 110 };
        Table.SelectionChanged += (_, _) => Refresh();
        Content = new StackPanel { Children = { _note, Table, _actions } };
        _answer = new FreshAnswer(this, LoadAsync);
    }

    public MatTable<T> Table { get; }

    /// <summary>The entries that are shown.</summary>
    public IReadOnlyList<T> Items { get; private set; } = [];

    /// <summary>The list is on its way.</summary>
    public bool IsLoading => _answer.IsAsking;

    internal Button? NewButton { get; private set; }

    internal Button? EditButton { get; private set; }

    internal Button? RemoveButton { get; private set; }

    /// <summary>What it says above the table; null for nothing (tests).</summary>
    internal string? Note => _note.IsVisible ? _note.Text : null;

    /// <summary>What the table says when there are none, and what it says without the server.</summary>
    public PartList<T> Texts(string empty, string offline)
    {
        (_emptyText, _offlineNote) = (empty, offline);
        return this;
    }

    /// <summary>The button for a new one, and what opens its form. <paramref name="needsList"/>: the form has to know the others.</summary>
    public PartList<T> WithNew(string text, Action open, bool needsList = false)
    {
        _newNeedsList = needsList;
        NewButton = Ui.Button("plus", text);
        NewButton.Click += (_, _) => open();
        _actions.Children.Add(NewButton);
        return this;
    }

    /// <summary>The button that opens one, also by a double click.</summary>
    public PartList<T> WithEdit(Action<T> open)
    {
        EditButton = Ui.Button("edit", CoreLanguage.T("Bearbeiten", "Edit"));
        EditButton.Click += (_, _) => OpenChosen();
        Table.ItemActivated += (_, _) => OpenChosen();
        _actions.Children.Add(EditButton);
        return this;

        void OpenChosen()
        {
            if (Table.SelectedItem is { } entry && _canChange() && _isAnswered)
            {
                open(entry);
            }
        }
    }

    /// <summary>The button that removes one, after a question.</summary>
    /// <param name="page">The page whose message line says what went wrong.</param>
    /// <param name="text">The word on the button.</param>
    /// <param name="question">The title and the sentence of the question.</param>
    /// <param name="remove">Removes it at the server.</param>
    public PartList<T> WithRemove(MatPage page, string text, Func<T, (string Title, string Message)> question, Func<T, WriteAttempt, Task> remove)
    {
        RemoveButton = Ui.Button("trash", text, "MatButton.Danger");
        MatActionBar.SetSeparated(RemoveButton, true);
        RemoveButton.Click += async (_, _) => await RemoveAsync();
        _actions.Children.Add(RemoveButton);
        return this;

        async Task RemoveAsync()
        {
            if (_isBusy || Table.SelectedItem is not { } entry)
            {
                return;
            }

            _isBusy = true;
            try
            {
                var (title, message) = question(entry);
                if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), title, message, text, isDestructive: true))
                {
                    await PageActions.RunAsync(page, () => remove(entry, new WriteAttempt()), button: RemoveButton);
                    _answer.Ask();
                }
            }
            finally
            {
                _isBusy = false;
                Refresh();
            }
        }
    }

    /// <summary>Asks the server again.</summary>
    public void Reload() => _answer.Ask();

    /// <summary>Switches the buttons to what is possible now.</summary>
    public void Refresh()
    {
        var canChange = _canChange() && !_isBusy;
        var canChangeOne = canChange && _isAnswered && Table.SelectedItem is not null;
        foreach (var (button, isPossible) in new[] { (NewButton, canChange && (_isAnswered || !_newNeedsList)), (EditButton, canChangeOne), (RemoveButton, canChangeOne) })
        {
            if (button is not null)
            {
                button.IsEnabled = isPossible;
            }
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        if (Items.Count == 0 && !Table.IsEmptyTextVisible)
        {
            Table.EmptyText = CoreLanguage.T("Wird geladen …", "Loading …");
        }

        var answer = await _load(ct);
        ct.ThrowIfCancellationRequested();
        switch (answer.State)
        {
            case AnswerState.Here:
                _isAnswered = true;
                Show(answer.Value!, null);
                break;
            case AnswerState.Missing:
                _isAnswered = false;
                Show([], CoreLanguage.T("Dieser Server kennt das noch nicht.", "This server does not know this yet."));
                break;
            case AnswerState.NotReached:
                Show(Items, _offlineNote);
                break;
            default:
                break; // the company changed meanwhile: what is shown stays
        }
    }

    private void Show(IReadOnlyList<T> items, string? note)
    {
        Items = items;
        (_note.Text, _note.IsVisible) = (note, note is not null);
        Table.EmptyText = note is null ? _emptyText : CoreLanguage.T("Nichts zu zeigen", "Nothing to show");
        Table.SetItems(items, _keyOf, selectFirst: false);
        Refresh();
    }
}
