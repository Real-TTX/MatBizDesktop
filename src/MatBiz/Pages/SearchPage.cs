using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatBiz.Contracts.Records;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// "Suche": one field, and below it the records with these words by kind. Enter opens the first, the arrow keys go to the others. It finds records, no commands. Without an answer of the server it
/// shows what this computer knows and says so; Enter and the server that is back ask again.
/// </summary>
public sealed class SearchPage : UserControl, IListsRecords
{
    /// <summary>How long the person has to pause before the server is asked.</summary>
    private static readonly TimeSpan Typing = TimeSpan.FromMilliseconds(250);

    private readonly MatPage _page = new(T("Suche", "Search"));
    private readonly TextBox _field = new() { Watermark = T("Kunde, Nummer, Artikel …", "Customer, number, item …"), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly List<Button> _rows = [];
    private CancellationTokenSource? _asked;
    private Task _search = Task.CompletedTask;
    private SearchResultDto _result = SearchResultDto.Empty;
    private AnswerState _state; // whose result it is: Here – the server's, else what this computer knows
    private bool _wasThere;
    private object? _client;

    public SearchPage()
    {
        Content = _page;
        _field.Themed("MatSearchBox");
        AutomationProperties.SetName(_field, T("Suche", "Search"));
        _field.TextChanged += (_, _) => Ask();
        _field.KeyDown += OnFieldKeyDown;

        // the field is as wide as its page up to a maximum, and stands at the left
        _page.SetToolbar(new Grid { ColumnDefinitions = { new ColumnDefinition { MaxWidth = _field.MaxWidth }, new ColumnDefinition(GridLength.Auto) }, Children = { _field } });
        Ui.WhileShown(this, Subscribe, Leave, OnShown);
        Show();
    }

    /// <summary>An answer is on its way.</summary>
    internal bool IsLoading => !_search.IsCompleted;

    internal TextBox Field => _field;

    /// <summary>What was found, one button each, in the order of the page.</summary>
    internal IReadOnlyList<Button> Rows => _rows;

    internal MatPage Page => _page;

    /// <summary>The keyboard starts in the field; what stands there is chosen, so typing begins a new search.</summary>
    public void FocusField()
    {
        _field.Focus(NavigationMethod.Tab);
        _field.SelectAll();
    }

    private string Words => (_field.Text ?? "").Trim();

    private void Subscribe()
    {
        Session.Changed += OnSessionChanged;
        SyncService.StatusChanged += OnStatusChanged;
        _wasThere = SyncService.CanWrite;
    }

    private void OnShown()
    {
        if (!ReferenceEquals(_client, Session.Client) || Words != _result.Text)
        {
            OnSessionChanged();
        }
        else if (_state == AnswerState.NotReached)
        {
            Ask(isTyping: false);
        }
    }

    /// <summary>It comes with every sync: only the server that is back is news. It is asked what it had no answer to.</summary>
    private void OnStatusChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        var isBack = SyncService.CanWrite && !_wasThere;
        _wasThere = SyncService.CanWrite;
        if (isBack && _state == AnswerState.NotReached && Ui.MainOf(this) is not null)
        {
            Ask(isTyping: false);
        }
    });

    private void Leave()
    {
        Session.Changed -= OnSessionChanged;
        SyncService.StatusChanged -= OnStatusChanged;
        _asked?.Cancel();
    }

    private void OnSessionChanged(object? sender, EventArgs e) => Ui.Post(OnSessionChanged);

    /// <summary>Another company has other records.</summary>
    private void OnSessionChanged()
    {
        if (ReferenceEquals(_client, Session.Client) && Words == _result.Text)
        {
            return;
        }

        _client = Session.Client;
        (_result, _state) = (SearchResultDto.Empty, AnswerState.Here);
        Show();
        Ask(isTyping: false);
    }

    /// <param name="isTyping">More letters may follow: it waits a moment.</param>
    /// <param name="isAsked">Enter: the server is asked although it was away a moment ago.</param>
    private void Ask(bool isTyping = true, bool isAsked = false)
    {
        _asked?.Cancel();
        _asked = new CancellationTokenSource();
        _search = SearchAsync(Words, isTyping, isAsked, _asked.Token);
    }

    private async Task SearchAsync(string words, bool isTyping, bool isAsked, CancellationToken ct)
    {
        try
        {
            if (words.Length < ShellService.ShortestSearch)
            {
                (_result, _state) = (new SearchResultDto(words, []), AnswerState.Here);
                Show();
                return;
            }

            if (isTyping)
            {
                await Pause.WaitAsync(Typing, ct);
            }

            var answer = await ShellService.SearchAsync(words, isAsked, ct);
            ct.ThrowIfCancellationRequested();
            if (answer.Value is { } result)
            {
                (_result, _state) = (result with { Text = words, Groups = [.. (result.Groups ?? []).Where(group => group.Items is { Count: > 0 })] }, answer.State);
                Show();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Log.Error("The search failed", exception); // nobody waits for this work
        }
    }

    private async void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Key == Key.Down && _rows.Count > 0)
        {
            e.Handled = true;
            _rows[0].Focus(NavigationMethod.Directional);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await OpenFirstAsync();
        }
    }

    /// <summary>Enter: the first record with the words that stand there now, not with those of a moment ago. A server that did not answer is asked once more before.</summary>
    private async Task OpenFirstAsync()
    {
        var words = Words;
        if (_result.Text != words || _state == AnswerState.NotReached)
        {
            Ask(isTyping: false, isAsked: true);
            var search = _search;
            await search;
            if (search != _search)
            {
                return; // somebody asked anew meanwhile: that Enter opens, not this one
            }
        }

        if (_result.Text == words && Words == words && _result.Groups.FirstOrDefault()?.Items[0] is { } first && Ui.MainOf(this) is { } window)
        {
            Open(window, first);
        }
    }

    PageSubject? IListsRecords.ChosenWithKeyboard => _rows.Find(row => row.IsFocused)?.Tag is RecordRef { } record && PageRegistry.FindRecord(record.Type) is not null ? new PageSubject(record.Type, record.Id) : null;

    private static void Open(PageWindow window, RecordSummaryDto record) => window.OpenRecord(record.Record.Type, record.Record.Id);

    private void Show()
    {
        var focused = _rows.Find(row => row.IsFocused);
        var (method, record) = (focused?.FocusWithin(), focused?.Tag);
        _rows.Clear();
        if (_result.Text.Length < ShellService.ShortestSearch)
        {
            _page.Body = new MatEmptyState("search", T("Wonach suchst du?", "What are you looking for?"), T("Gib einen Namen oder eine Nummer ein.", "Enter a name or a number."));
            return;
        }

        var said = Sentence() is { } sentence ? Ui.Text(sentence, "MatText.Muted") : null;
        if (said is not null)
        {
            (said.VerticalAlignment, said.TextWrapping) = (VerticalAlignment.Top, TextWrapping.Wrap);
            AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        }

        if (_result.Groups.Count == 0)
        {
            _page.Body = said;
            if (method is { } back)
            {
                _field.Focus(back);
            }

            return;
        }

        var groups = new StackPanel { Spacing = MatTokens.Size.Space4, Margin = new Thickness(4, 4, 16, 8) };
        if (said is not null)
        {
            groups.Children.Add(said);
        }

        foreach (var group in _result.Groups)
        {
            var rows = new StackPanel();
            rows.Children.AddRange(group.Items.Select(item => Row(group, item)));
            groups.Children.Add(HomeTiles.Card(group.Title, group.Items.Count, null, null, rows, isMore: group.Items.Count >= ShellService.MostOfAKind));
        }

        _page.Body = new ScrollViewer { Content = groups, Margin = new Thickness(-4, -4, -16, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        if (method is { } how)
        {
            // the server that is back brought other rows: the keyboard stays at its record, or goes to the field
            Dispatcher.UIThread.Post(() => (_rows.Find(row => Equals(row.Tag, record)) ?? (InputElement)_field).Focus(how), DispatcherPriority.Loaded);
        }
    }

    /// <summary>What is said about the result: that nothing was found only when somebody looked, and that the records are the ones of this computer. Null: the records speak for themselves.</summary>
    private string? Sentence()
    {
        var isEmpty = _result.Groups.Count == 0;
        return _state switch
        {
            AnswerState.Here => isEmpty ? F("Zu „{0}“ gibt es keine Treffer.", "Nothing was found for “{0}”.", _result.Text) : null,
            AnswerState.Missing => isEmpty
                ? T("Dieser Server hat keine Suche.", "This server has no search.")
                : T("Dieser Server hat keine Suche, das sind die Treffer auf diesem Computer.", "This server has no search, these are the matches on this computer."),
            _ when !isEmpty => T("Der Server antwortet nicht, das sind die Treffer auf diesem Computer.", "The server does not answer, these are the matches on this computer."),
            _ when SyncService.Status.State == SyncState.Offline && Cache.CanSearch =>
                F("Der Server antwortet nicht, und auf diesem Computer gibt es zu „{0}“ keine Treffer.", "The server does not answer, and nothing was found for “{0}” on this computer.", _result.Text),
            _ => T("Der Server antwortet nicht, mit Enter fragst du ihn noch einmal.", "The server does not answer, press Enter to ask it again."),
        };
    }

    private Control Row(SearchGroupDto group, RecordSummaryDto item)
    {
        var isInBrowser = PageRegistry.FindRecord(item.Record.Type) is null;
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { Ui.Cell(MatLayout.IconTile(NavViews.IconOf(item.Icon ?? group.Icon), 32, 16, MatTone.Accent), 0, 0) } };
        var words = HomeTiles.TwoLines(item.Title, item.Subtitle);
        words.Margin = new Thickness(12, 0);
        content.Children.Add(Ui.Cell(words, 0, 1));
        if (isInBrowser)
        {
            content.Children.Add(Ui.Cell(NavViews.ExternalSign(), 0, 2));
        }

        var row = HomeTiles.ButtonRow(content, string.Join(", ", new[] { item.Title, item.Subtitle }.Where(text => !string.IsNullOrEmpty(text))), () =>
        {
            if (Ui.MainOf(this) is { } window)
            {
                Open(window, item);
            }
        }, out var button);
        if (isInBrowser)
        {
            ToolTip.SetTip(button, NavViews.InBrowser);
            AutomationProperties.SetHelpText(button, NavViews.InBrowser);
        }

        button.Tag = item.Record;
        if (!isInBrowser)
        {
            NewWindow.OfferFor(button, new PageSubject(item.Record.Type, item.Record.Id));
        }

        button.KeyDown += OnRowKeyDown;
        _rows.Add(button);
        return row;
    }

    /// <summary>The arrow keys go through the records across the kinds; above the first one is the field.</summary>
    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Up or Key.Down or Key.Home or Key.End))
        {
            return;
        }

        e.Handled = true;
        var at = _rows.IndexOf((Button)sender!);
        var next = e.Key switch
        {
            Key.Up => at - 1,
            Key.Down => Math.Min(at + 1, _rows.Count - 1),
            Key.Home => 0,
            _ => _rows.Count - 1,
        };
        if (next < 0)
        {
            _field.Focus(NavigationMethod.Directional);
        }
        else
        {
            _rows[next].Focus(NavigationMethod.Directional);
        }
    }
}
