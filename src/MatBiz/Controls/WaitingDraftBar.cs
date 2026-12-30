using Avalonia;
using Avalonia.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Pages;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>What a form says about its draft while that waits for the server or was not taken, with the button that leads on. Hidden for every other document.</summary>
internal sealed class WaitingDraftBar : UserControl
{
    private readonly MatInfoBar _message = new();
    private Guid? _compares;

    public WaitingDraftBar()
    {
        IsVisible = false;
        Margin = new Thickness(0, 0, 0, MatTokens.Size.Space3);
        OpenButton.Margin = new Thickness(MatTokens.Size.Space3, 0, 0, 0);
        OpenButton.Click += (_, _) => Ui.MainOf(this)?.ShowOutbox(_compares);
        Content = new DockPanel { Children = { Ui.Docked(OpenButton, Dock.Right), _message } };
    }

    /// <summary>"Vergleichen" at a conflict, else the page of all that waits.</summary>
    internal Button OpenButton { get; } = Ui.Button("list", OutboxViews.Title);

    /// <summary>What it says; null while it is hidden.</summary>
    internal string? Text => IsVisible ? _message.Text : null;

    public void Show(OutboxEntry? entry)
    {
        IsVisible = entry is not null;
        if (entry is null)
        {
            return;
        }

        var (text, severity) = entry switch
        {
            { IsGone: true } => (T("Deine Änderung ist nicht übertragen, der Beleg ist am Server gelöscht.", "Your change is not transferred, the document was deleted at the server."), MatInfoSeverity.Error),
            { State: OutboxState.Conflict } => (T("Deine Änderung ist nicht übertragen, am Server steht inzwischen eine andere.", "Your change is not transferred, the server has another one by now."), MatInfoSeverity.Error),
            { State: OutboxState.Refused } => (F("Nicht übertragen: {0}", "Not transferred: {0}", entry.Error ?? ""), MatInfoSeverity.Error),
            { State: OutboxState.Sent } => (OutboxViews.ReasonOf(entry), MatInfoSeverity.Info),
            _ => (T("Ohne Netz gespeichert. Preise und Bestand können sich bis zum Abgleich ändern.", "Saved offline. Prices and stock may change until the sync."), MatInfoSeverity.Info),
        };
        if (Text != text || _message.Severity != severity)
        {
            _message.Show(text, severity);
        }

        OpenButton.IsVisible = entry.State is OutboxState.Conflict or OutboxState.Refused;
        _compares = entry.State == OutboxState.Conflict ? entry.Id : null;
        OpenButton.Content = _compares is null ? new MatIconLabel("list", OutboxViews.Title) : new MatIconLabel("columns", T("Vergleichen", "Compare"));
    }
}
