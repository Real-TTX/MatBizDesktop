using Avalonia.Controls;
using MatDesktop;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;

namespace MatBiz.Pages;

/// <summary>What every page says and does with a connection: its state in words, and "Trennen".</summary>
internal static class ConnectionViews
{
    /// <summary>The state in a word.</summary>
    public static string Word(ConnectionState state) => state switch
    {
        ConnectionState.Connected => T("Verbunden", "Connected"),
        ConnectionState.Lost => T("Nicht angemeldet", "Not signed in"),
        _ => T("Nicht möglich", "Not possible"),
    };

    /// <summary>The state in a sentence, with what is wrong.</summary>
    public static string Sentence(Connection connection) => connection.State switch
    {
        ConnectionState.Connected => F("Verbunden mit {0}.", "Connected to {0}.", connection.Host),
        ConnectionState.Lost => T("Dieser Computer ist am Server nicht mehr angemeldet.", "This computer is no longer signed in at the server."),
        _ => T("Dieser Server kennt die Anmeldung im Browser noch nicht.", "This server doesn’t know the sign-in in the browser yet."),
    };

    public static MatStatePill Pill(ConnectionState state) => state switch
    {
        ConnectionState.Connected => new MatStatePill(Word(state), "check-circle", MatTone.Success),
        ConnectionState.Lost => new MatStatePill(Word(state), "alert", MatTone.Danger),
        _ => new MatStatePill(Word(state), "x-circle", MatTone.Danger),
    };

    /// <summary>
    /// "Trennen": asks first, then signs this computer off at the server and removes the connection here. When the server does not confirm it, the person decides whether to disconnect only here.
    /// False: the connection is still there.
    /// </summary>
    public static async Task<bool> DisconnectAsync(Window? owner, Connection connection)
    {
        var (count, isUnclear) = await Task.Run(() => Outbox.CountOf(connection.Id));
        var hasDrafts = count > 0 || isUnclear;
        if (hasDrafts ? !await OutboxViews.AskToDropAllAsync(owner, count, connection.Host, T("Verwerfen und trennen", "Discard and disconnect"))
            : !await ConfirmDialog.AskAsync(owner, T("Verbindung trennen?", "Disconnect?"),
                F("MatBiz arbeitet dann auf diesem Computer nicht mehr mit {0}, die Daten dort bleiben.", "MatBiz no longer works with {0} on this computer then, the data there stays.", connection.Host),
                T("Trennen", "Disconnect"), isDestructive: true, icon: "logout"))
        {
            return false;
        }

        if (await ConnectionService.DisconnectAsync(connection.Id, discardsDrafts: hasDrafts))
        {
            return true;
        }

        return await ConfirmDialog.AskAsync(owner, T("Nur hier trennen?", "Disconnect only here?"),
                T("Der Server hat das nicht bestätigt: Dort bleibt dieser Computer unter „Verbundene Geräte“ stehen, bis du ihn dort trennst.",
                    "The server did not confirm it: this computer stays in its list “Connected devices” until you disconnect it there."),
                T("Hier trennen", "Disconnect here"), isDestructive: true, icon: "logout",
                link: (T("Geräte am Server", "Devices at the server"), connection.DevicesUrl))
            && await ConnectionService.DisconnectAsync(connection.Id, onlyHere: true, discardsDrafts: hasDrafts);
    }
}
