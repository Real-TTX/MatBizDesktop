using Avalonia.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Controls;

/// <summary>
/// Why nothing can be changed here: "Offline lesbar – Schreiben braucht den Server", for every page with buttons that change something. It shows itself while the server cannot be reached; a page
/// only puts it in its place. With a right it also says when the person may only read, with a reason of the page's own that comes first.
/// </summary>
public sealed class OfflineNote : UserControl
{
    private readonly InfoBar _note = new();
    private readonly string? _right;
    private readonly Func<string?>? _reason;

    /// <param name="right">The right the buttons need (<c>contacts.write</c>); null: the page needs none.</param>
    /// <param name="reason">What else stands in the way; null, or an answer of null: nothing. The page calls <see cref="Refresh"/> when it changes.</param>
    public OfflineNote(string? right = null, Func<string?>? reason = null)
    {
        (_right, _reason) = (right, reason);
        Content = _note;
        Ui.WhileShown(this, () =>
        {
            SyncService.StatusChanged += OnChanged;
            Session.Changed += OnChanged;
        }, () =>
        {
            SyncService.StatusChanged -= OnChanged;
            Session.Changed -= OnChanged;
        }, Refresh);
    }

    /// <summary>What it says; null while it is hidden.</summary>
    internal string? Text => _note.IsVisible ? _note.Text : null;

    public void Refresh()
    {
        var text = _reason?.Invoke()
            ?? (_right is not null && Session.Company is not null && !Session.Can(_right) ? T("Du kannst hier nur lesen, zum Ändern fehlt dir das Recht.", "You can only read here, you don’t have the right to make changes.")
                : SyncService.Status.State switch
                {
                    SyncState.Offline => T("Offline lesbar – Schreiben braucht den Server", "Readable offline – changes need the server"),
                    SyncState.Lost => T("Zum Schreiben melde dich unter „Verbindungen“ neu an.", "To make changes, sign in again under “Connections”."),
                    _ => null,
                });
        if (text is null)
        {
            _note.Hide();
        }
        else if (!_note.IsVisible || _note.Text != text)
        {
            _note.Show(text, InfoSeverity.Info);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);
}
