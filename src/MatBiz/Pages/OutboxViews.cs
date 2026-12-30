using Avalonia.Controls;
using Avalonia.Media;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>What the pages say and ask about a draft that waits for the server.</summary>
internal static class OutboxViews
{
    public static string Title => T("Nicht übertragen", "Not transferred");

    public static string MadeNew => T("Als neuer Entwurf angelegt.", "Created as a new draft.");

    /// <summary>A new draft has the moment it was written, a changed one the number or the subject it has at the server.</summary>
    public static string NameOf(OutboxEntry entry) => entry.Operation == OutboxOperation.Create ? DocumentService.NameOf(entry)
        : Outbox.DocumentOf(entry) is { } document ? document.Number ?? F("Entwurf vom {0}", "Draft of {0}", Controls.Formats.Date(document.DocumentDate)) : T("Entwurf", "Draft");

    /// <summary>Why the entry is still here.</summary>
    public static string ReasonOf(OutboxEntry entry) => entry switch
    {
        { IsGone: true } => T("Am Server gelöscht.", "Deleted at the server."),
        { State: OutboxState.Conflict } => T("Am Server inzwischen geändert.", "Changed at the server meanwhile."),
        { Error: { Length: > 0 } error } => error,
        { State: OutboxState.Sent } when Outbox.IsOnTheWay(entry) => T("Wird gerade gesendet.", "Being sent right now."),
        { State: OutboxState.Sent } => T("Gesendet, die Antwort des Servers fehlt noch.", "Sent, the answer of the server is still missing."),
        _ => T("Geht von selbst, sobald der Server da ist.", "Goes by itself once the server is there."),
    };

    /// <summary>Words that go on in the next line in a narrow window; the whole of them is the tooltip.</summary>
    public static TextBlock WrappedCell(string words, int lines, bool isStrong = false)
    {
        var cell = MatTable.TextCell(words, isStrong: isStrong);
        (cell.TextWrapping, cell.MaxLines, cell.TextTrimming) = (TextWrapping.Wrap, lines, TextTrimming.CharacterEllipsis);
        ToolTip.SetTip(cell, cell.Text);
        return cell;
    }

    public static Button NewButton() => Ui.Button("plus", T("Als neuen Entwurf anlegen", "Create as a new draft"));

    /// <summary>"Verwerfen": asks, and says what is lost. False: it stays.</summary>
    public static async Task<bool> DiscardAsync(Window? owner, OutboxEntry entry, HoldWatch holds)
    {
        var message = entry switch
        {
            { State: OutboxState.Sent } => T("Vielleicht ist er schon am Server angekommen, dann bleibt er dort.", "It may have arrived at the server already, then it stays there."),
            { IsGone: false } and ({ Operation: OutboxOperation.Update } or { State: OutboxState.Conflict }) => T("Deine Änderungen sind dann weg, am Server bleibt der Beleg, wie er ist.", "Your changes are gone then, at the server the document stays as it is."),
            _ => T("Er steht nur auf diesem Computer und ist danach weg.", "It is only on this computer and is gone after that."),
        };
        if (!await ConfirmDialog.AskAsync(owner, T("Entwurf verwerfen?", "Discard the draft?"), message, T("Verwerfen", "Discard"), isDestructive: true))
        {
            return false;
        }

        DemandNotTypedIn(entry, holds); // typed there while the question stood
        await Outbox.DiscardAsync(entry);
        return true;
    }

    /// <summary>
    /// What takes a draft away waits for what somebody types in it in another window. A window that only shows it follows by itself: from there the person comes here to decide a conflict.
    /// </summary>
    /// <exception cref="BusinessException">Something is typed there.</exception>
    public static void DemandNotTypedIn(OutboxEntry entry, HoldWatch holds)
    {
        if (holds.IsTypedIn(new PageSubject(entry.Kind, entry.RecordId)))
        {
            throw new BusinessException(HoldWatch.InputReason);
        }
    }

    /// <summary>„3 Entwürfe warten“</summary>
    public static string CountText(int count) => count == 1 ? T("1 Entwurf wartet", "1 draft is waiting") : F("{0} Entwürfe warten", "{0} drafts are waiting", count);

    /// <summary>
    /// How many drafts wait in the connection while this computer is not signed in there; 0 when it is. No company is open then, so <see cref="Outbox.Entries"/> knows none of them. The files are read,
    /// but not on the thread of the window. Unclear: there is one nobody can read here.
    /// </summary>
    public static async Task<(int Count, bool IsUnclear)> CountWhileLostAsync() =>
        SyncService.Status.State == SyncState.Lost && ConnectionService.Current is { } connection ? await Task.Run(() => Outbox.CountOf(connection.Id)) : (0, false);

    /// <summary>Whether what waits in a connection may go with it. <paramref name="count"/> 0: there is a file nobody can read here.</summary>
    public static Task<bool> AskToDropAllAsync(Window? owner, int count, string host, string confirm) => ConfirmDialog.AskAsync(owner,
        count == 0 ? T("Wartende Entwürfe verwerfen?", "Discard waiting drafts?") : count == 1 ? T("1 Entwurf wartet noch", "1 draft is still waiting") : F("{0} Entwürfe warten noch", "{0} drafts are still waiting", count),
        count == 0 ? F("Hier liegen Entwürfe für {0}, die MatBiz nicht lesen kann, danach sind sie weg.", "There are drafts for {0} here that MatBiz can’t read, after this they are gone.", host)
            : count == 1 ? F("Er ist noch nicht bei {0} und danach weg.", "It is not at {0} yet and is gone after this.", host) : F("Sie sind noch nicht bei {0} und danach weg.", "They are not at {0} yet and are gone after this.", host),
        confirm, isDestructive: true, icon: "logout");
}
