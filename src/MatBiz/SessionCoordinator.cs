using Avalonia.Threading;
using MatBiz.Core.Business;

namespace MatBiz;

/// <summary>
/// When to ask the server who is signed in: at the start of the program, then every quarter of an hour, and every minute as long as it has not answered. What a person does (check, change the
/// company, sign in) asks by itself.
/// </summary>
internal static class SessionCoordinator
{
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMinutes(1) };

    public static void Start()
    {
        Timer.Tick += async (_, _) => await RefreshIfDueAsync();
        Timer.Start();
        Ui.Post(async () => await ConnectionService.OpenLastAsync());
    }

    internal static Task RefreshIfDueAsync() => Session.IsDue ? ConnectionService.QuietlyAsync(() => Session.RefreshAsync()) : Task.CompletedTask;
}
