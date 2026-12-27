using MatBiz.Contracts.Notifications;
using MatBiz.Contracts.Client;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// Where the notices of <see cref="Notices"/> come from, apart from the incoming folder: the notifications of the person at the server (asked once a minute, for the stream of changes does not have
/// them), a print of the background that failed, and a server that is away for longer than a moment.
/// </summary>
public static class NoticeSources
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>More new ones at once become one notice.</summary>
    private const int MostAtOnce = 3;

    private static readonly Lock Gate = new();
    private static CancellationTokenSource? _stop;
    private static (Guid Connection, Guid? Company, DateTimeOffset Newest, HashSet<Guid> Seen)? _known;
    private static bool _wasOnline;
    private static bool _isToldAway;
    private static int _away;

    public static void Start()
    {
        lock (Gate)
        {
            if (_stop is not null)
            {
                return;
            }

            _stop = new CancellationTokenSource();
        }

        PrintQueue.Failed += OnPrintFailed;
        var stop = _stop.Token;
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await LookAsync(stop).ConfigureAwait(false);
                    await Pause.WaitAsync(Interval, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
            }
        }, CancellationToken.None);
    }

    public static void Stop()
    {
        CancellationTokenSource? stop;
        lock (Gate)
        {
            (stop, _stop) = (_stop, null);
        }

        if (stop is not null)
        {
            PrintQueue.Failed -= OnPrintFailed;
            stop.Cancel();
        }
    }

    /// <summary>Asks once what is new. What was there before MatBiz started, or before the company was opened, is no news.</summary>
    public static async Task LookAsync(CancellationToken ct = default)
    {
        LookAtConnection();
        if (SyncService.Status.State != SyncState.Online || !SettingsService.Get().ShowNotices || Session.Access is not { } access)
        {
            return;
        }

        var answer = await ShellService.AskAsync("notifications?unread=true&pageSize=20", ShellJson.Default.PageResultNotificationDto, ct).ConfigureAwait(false);
        if (answer.Value?.Items is not { } items)
        {
            return; // no answer, or a key that stands for no person
        }

        List<NotificationDto> news = [];
        lock (Gate)
        {
            if (_known is not { } known || known.Connection != access.ConnectionId || known.Company != access.Company)
            {
                _known = (access.ConnectionId, access.Company, items.Select(item => item.CreatedUtc).DefaultIfEmpty(DateTimeOffset.MinValue).Max(), [.. items.Select(item => item.Id)]);
                return;
            }

            news = [.. items.Where(item => item.CreatedUtc >= known.Newest && !known.Seen.Contains(item.Id)).OrderBy(item => item.CreatedUtc)];
            known.Seen.UnionWith(news.Select(item => item.Id));
            _known = known with { Newest = news.Count > 0 ? news[^1].CreatedUtc : known.Newest };
        }

        if (news.Count > MostAtOnce)
        {
            Notices.Show(new Notice(F("{0} neue Benachrichtigungen", "{0} new notifications", news.Count), news[^1].Title, Target: new NoticeTarget(Href: "/Notifications")));
            return;
        }

        foreach (var item in news)
        {
            Notices.Show(new Notice(item.Title, item.Body ?? "", Target: new NoticeTarget(item.Record?.Type, item.Record?.Id, Notification: item.Id)));
        }
    }

    /// <summary>The person opened it here: the server need not show it as new. When that does not work it stays new, and nobody has to know.</summary>
    public static async Task MarkReadAsync(Guid notification)
    {
        if (Session.Client is not { } client)
        {
            return;
        }

        try
        {
            await client.PostAsync($"notifications/{notification:D}/read", null, ShellJson.Default.NotificationDto, null).ConfigureAwait(false);
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception))
        {
            Log.Info($"A notification was not marked as read: {ApiErrors.Kind(exception)}");
        }
    }

    internal static void Reset()
    {
        Stop();
        lock (Gate)
        {
            (_known, _wasOnline, _isToldAway, _away) = (null, false, false, 0);
        }
    }

    /// <summary>A connection that is away for a moment is no news; the footer shows it all the time.</summary>
    private static void LookAtConnection()
    {
        var status = SyncService.Status;
        if (status.State is SyncState.Online or SyncState.None)
        {
            (_wasOnline, _isToldAway, _away) = (status.State == SyncState.Online, false, 0);
            return;
        }

        if (!_wasOnline || _isToldAway || status.State == SyncState.Syncing || (status.State == SyncState.Offline && ++_away < 2))
        {
            return;
        }

        _isToldAway = true;
        Notices.Show(status.State == SyncState.Lost
            ? new Notice(T("Abgemeldet", "Signed out"), ApiErrors.SignedOff, IsWarning: true)
            : new Notice(T("Keine Verbindung", "No connection"), F("{0} antwortet nicht, MatBiz versucht es weiter.", "{0} does not answer, MatBiz keeps trying.", status.Host ?? T("Der Server", "The server")), IsWarning: true));
    }

    private static void OnPrintFailed(object? sender, PrintFailure failure) => Notices.Show(new Notice(F("{0} nicht gedruckt", "{0} not printed", failure.Task.Title), failure.Reason, IsWarning: true,
        failure.Task.Document is { } id && DocumentService.RowOf(id) is { } row ? new NoticeTarget(row.TypeId, id) : null));
}
