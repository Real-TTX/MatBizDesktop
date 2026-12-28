using Avalonia.Threading;
using MatBiz.Core.Business;
using MatBiz.Pages;

namespace MatBiz;

/// <summary>
/// "Beenden" while drafts wait for the server: nobody is asked, for they stay on this computer. The window goes, a notice says it, and MatBiz ends a moment later. Whoever starts MatBiz again in that
/// moment has it back.
/// </summary>
internal static class EndingHint
{
    /// <summary>Long enough to read one sentence; the notice itself goes with the program.</summary>
    private static readonly TimeSpan Moment = TimeSpan.FromSeconds(4);

    private static DispatcherTimer? _timer;
    private static Action? _end;

    /// <summary>Tests: the moment is over when <see cref="Finish"/> is called.</summary>
    internal static bool WaitsForTests { get; set; }

    internal static bool IsRunning => _end is not null;

    /// <summary>Ends now when nothing waits, or after the notice.</summary>
    public static void End(MainWindow window, Action end)
    {
        if (IsRunning)
        {
            return;
        }

        var count = Outbox.CountAll();
        if (count == 0 || !SettingsService.Get().ShowNotices)
        {
            end();
            return;
        }

        _end = end;
        window.Hide();
        Notices.Show(new Notice(OutboxViews.CountText(count), count == 1 ? T("Er bleibt hier und geht beim nächsten Start an den Server.", "It stays here and goes to the server at the next start.")
            : T("Sie bleiben hier und gehen beim nächsten Start an den Server.", "They stay here and go to the server at the next start.")));
        if (!WaitsForTests)
        {
            _timer = new DispatcherTimer(Moment, DispatcherPriority.Normal, (_, _) => Finish());
            _timer.Start();
        }
    }

    /// <summary>The window is wanted again.</summary>
    public static void Cancel()
    {
        _timer?.Stop();
        (_timer, _end) = (null, null);
    }

    internal static void Finish()
    {
        var end = _end;
        Cancel();
        end?.Invoke();
    }
}
