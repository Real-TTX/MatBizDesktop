using Avalonia.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Controls;

/// <summary>
/// Keeps an answer that only the server can give (the menu with its counts, "Heute") fresh while <paramref name="owner"/> is seen: it asks when the owner is shown, when the company or the person's
/// rights changed, when records changed, when the server is back, and when the person comes back to the window after a while. One question at a time: what happens meanwhile makes one more
/// afterwards, another subject ends the question before.
/// </summary>
internal sealed class FreshAnswer
{
    /// <summary>An answer older than this is asked for again when the person comes back to the window.</summary>
    internal static readonly TimeSpan GoodFor = TimeSpan.FromSeconds(10);

    private readonly Control _owner;
    private readonly Func<CancellationToken, Task> _ask;
    private CancellationTokenSource? _question;
    private bool _isWantedAgain;
    private bool _isStale;
    private bool _wasReady;
    private DateTimeOffset? _askedAt;
    private object? _client;
    private Window? _window;

    /// <param name="owner">The control that shows the answer.</param>
    /// <param name="ask">Asks and shows; it leaves alone what is shown when the token ends.</param>
    public FreshAnswer(Control owner, Func<CancellationToken, Task> ask)
    {
        (_owner, _ask) = (owner, ask);
        Ui.WhileShown(owner, Subscribe, Unsubscribe, () => Ask());
    }

    /// <summary>A question is on its way (the pictures and the tests wait for it).</summary>
    public bool IsAsking => _question is not null;

    /// <summary>Asks now. <paramref name="isOther"/>: something else is wanted than before, the answer on its way is of no use.</summary>
    public async void Ask(bool isOther = false)
    {
        if (_window is null)
        {
            return;
        }

        if (!_owner.IsEffectivelyVisible)
        {
            _isStale = true; // in the tray nobody sees it
            return;
        }

        if (_question is not null && !isOther)
        {
            _isWantedAgain = true;
            return;
        }

        _question?.Cancel();
        using var question = _question = new CancellationTokenSource();
        try
        {
            do
            {
                (_isWantedAgain, _isStale, _askedAt) = (false, false, AppClock.UtcNow);
                await _ask(question.Token);
            }
            while (_isWantedAgain && _question == question);
        }
        catch (OperationCanceledException) when (question.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Log.Error("An answer of the server was not shown", exception); // nobody waits for this work
        }
        finally
        {
            if (_question == question)
            {
                _question = null;
            }
        }
    }

    private static bool IsReady => SyncService.Status is { CanWrite: true, IsFilling: false };

    private void Subscribe()
    {
        (_client, _wasReady) = (Session.Client, IsReady);
        _window = Ui.WindowOf(_owner);
        Session.Changed += OnSessionChanged;
        SyncService.StatusChanged += OnStatusChanged;
        Cache.Changed += OnCacheChanged;
        if (_window is not null)
        {
            _window.Activated += OnActivated;
        }
    }

    private void Unsubscribe()
    {
        Session.Changed -= OnSessionChanged;
        SyncService.StatusChanged -= OnStatusChanged;
        Cache.Changed -= OnCacheChanged;
        if (_window is not null)
        {
            _window.Activated -= OnActivated;
            _window = null;
        }

        _question?.Cancel();
        _question = null;
    }

    private void OnSessionChanged(object? sender, EventArgs e) => WhileShown(() =>
    {
        var isOther = !ReferenceEquals(_client, Session.Client);
        _client = Session.Client;
        Ask(isOther);
    });

    /// <summary>It comes with every sync: only the server that is back, or a cache that is full, is news.</summary>
    private void OnStatusChanged(object? sender, EventArgs e) => WhileShown(() =>
    {
        var isBack = IsReady && !_wasReady;
        _wasReady = IsReady;
        if (isBack)
        {
            Ask();
        }
    });

    /// <summary>Not while the cache is being filled: that is hundreds of changes nobody made.</summary>
    private void OnCacheChanged(object? sender, CacheChangedEventArgs e) => WhileShown(() =>
    {
        if (IsReady)
        {
            Ask();
        }
    });

    private void OnActivated(object? sender, EventArgs e)
    {
        if (_isStale || (_askedAt is { } at && (AppClock.UtcNow - at).Duration() >= GoodFor))
        {
            Ask();
        }
    }

    /// <summary>On the UI thread, unless the owner is gone by then.</summary>
    private void WhileShown(Action action) => Ui.Post(() =>
    {
        if (_window is not null)
        {
            action();
        }
    });
}
