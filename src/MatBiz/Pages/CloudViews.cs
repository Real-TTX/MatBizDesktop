using Avalonia.Controls;
using MatDesktop;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;

namespace MatBiz.Pages;

/// <summary>What the pages say and do with the sign-in at MatCloud: its state in words, and "Trennen".</summary>
internal static class CloudViews
{
    /// <summary>The state in a word.</summary>
    public static string Word(CloudState state) => state switch
    {
        CloudState.Connected => T("Verbunden", "Connected"),
        CloudState.SwitchedOff => T("Ausgeschaltet", "Switched off"),
        _ => T("Nicht angemeldet", "Not signed in"),
    };

    /// <summary>The state in a sentence; what MatCloud says about MatBiz being switched off stands there in its own words.</summary>
    public static string Sentence(CloudAccount? account) => account?.State switch
    {
        CloudState.Connected => F("Angemeldet als {0}.", "Signed in as {0}.", account.UserName),
        CloudState.SwitchedOff => account.Notice,
        CloudState.Lost => T("Dieser Computer ist bei MatCloud nicht mehr angemeldet.", "This computer is no longer signed in at MatCloud."),
        _ => T("Melde dich an, dann stehen hier die Server deiner anderen Computer.", "Sign in to see the servers of your other computers here."),
    };

    /// <summary>
    /// "Trennen": asks first, then MatCloud forgets this computer. When it does not confirm that, the person decides whether to disconnect only here. False: the sign-in is still there.
    /// </summary>
    public static async Task<bool> DisconnectAsync(Window? owner, CloudAccount account)
    {
        if (!await ConfirmDialog.AskAsync(owner, T("MatCloud trennen?", "Disconnect MatCloud?"),
                T("Deine Server bleiben auf diesem Computer verbunden.", "Your servers stay connected on this computer."),
                T("Trennen", "Disconnect"), isDestructive: true, icon: "logout"))
        {
            return false;
        }

        if (await CloudService.DisconnectAsync())
        {
            return true;
        }

        return await ConfirmDialog.AskAsync(owner, T("Nur hier trennen?", "Disconnect only here?"),
                T("MatCloud hat das nicht bestätigt: Dort bleibt dieser Computer unter „Geräte“ stehen, bis du ihn dort trennst.",
                    "MatCloud did not confirm it: this computer stays in its list “Devices” until you disconnect it there."),
                T("Hier trennen", "Disconnect here"), isDestructive: true, icon: "logout", link: (account.Host, account.ServerUrl))
            && await CloudService.DisconnectAsync(onlyHere: true);
    }
}
