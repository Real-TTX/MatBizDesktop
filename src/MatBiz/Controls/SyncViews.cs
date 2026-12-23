using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Pages;

namespace MatBiz.Controls;

/// <summary>The state of the open connection as the window shows it, the same at the company in the title bar and at the foot of the menu. Never the colour alone.</summary>
internal static class SyncViews
{
    /// <summary>The key of the colour of the dot: green – the server answers; grey – it does not (yet); red – this computer is not signed in any more; null without a connection.</summary>
    public static string? Dot(Connection? connection, SyncStatus status) => connection switch
    {
        null => null,
        { State: not ConnectionState.Connected } => "Mat.Danger",
        _ => IsAnswering(status) ? "Mat.Success" : "Mat.TextFaint",
    };

    /// <summary>The state of a connection that is open, in a sentence.</summary>
    public static string Sentence(Connection connection, SyncStatus status) => connection.State != ConnectionState.Connected || IsAnswering(status)
        ? ConnectionViews.Sentence(connection)
        : status.State == SyncState.Offline
            ? F("Ohne Verbindung zu {0}.", "No connection to {0}.", connection.Host)
            : F("{0} hat noch nicht geantwortet.", "{0} has not answered yet.", connection.Host);

    /// <summary>A sync that has just begun says nothing yet: then it counts whether the server said who is signed in.</summary>
    private static bool IsAnswering(SyncStatus status) => status.State switch
    {
        SyncState.Online => true,
        SyncState.Offline => false,
        _ => status.CanWrite || (Session.Me is not null && !Session.IsDue),
    };
}
