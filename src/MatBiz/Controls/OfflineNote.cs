using Avalonia.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Controls;

/// <summary>"Offline lesbar – Schreiben braucht den Server": for every page with buttons that change something. It shows itself while the server cannot be reached; a page only puts it in its place.</summary>
public sealed class OfflineNote : UserControl
{
    private readonly InfoBar _note = new();

    public OfflineNote()
    {
        Content = _note;
        Ui.WhileShown(this, () => SyncService.StatusChanged += OnStatusChanged, () => SyncService.StatusChanged -= OnStatusChanged, Load);
    }

    /// <summary>What it says; null while it is hidden.</summary>
    internal string? Text => _note.IsVisible ? _note.Text : null;

    private void OnStatusChanged(object? sender, EventArgs e) => Ui.Post(Load);

    private void Load()
    {
        var isOffline = SyncService.Status.State == SyncState.Offline;
        if (isOffline && !_note.IsVisible)
        {
            _note.Show(T("Offline lesbar – Schreiben braucht den Server", "Readable offline – changes need the server"), InfoSeverity.Info);
        }
        else if (!isOffline)
        {
            _note.Hide();
        }
    }
}
