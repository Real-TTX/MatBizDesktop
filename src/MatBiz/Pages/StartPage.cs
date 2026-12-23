using Avalonia.Controls;
using MatDesktop;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Pages;

/// <summary>What MatBiz shows first: the way to a server, or the company it works in (D-04 brings the page „Heute“).</summary>
public sealed class StartPage : UserControl
{
    private readonly MatPage _page = new(T("Start", "Home"));
    private string? _sentence;

    public StartPage()
    {
        Content = _page;
        Ui.WhileShown(this, Subscribe, Unsubscribe, Load);
        Load();
    }

    /// <summary>"Server verbinden" or "Neu verbinden"; null while MatBiz is connected.</summary>
    internal Button? ActionButton { get; private set; }

    private void Subscribe()
    {
        ConnectionService.Changed += OnChanged;
        Session.Changed += OnChanged;
        SyncService.StatusChanged += OnStatusChanged;
    }

    private void Unsubscribe()
    {
        ConnectionService.Changed -= OnChanged;
        Session.Changed -= OnChanged;
        SyncService.StatusChanged -= OnStatusChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Load);

    /// <summary>It comes with every sync: the page only changes when it says something else.</summary>
    private void OnStatusChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (ConnectionService.Current is { } connection && SyncViews.Sentence(connection, SyncService.Status) != _sentence)
        {
            Load();
        }
    });

    private void Load()
    {
        ActionButton = null;
        _sentence = ConnectionService.Current is { } current ? SyncViews.Sentence(current, SyncService.Status) : null;
        _page.Body = ConnectionService.Current switch
        {
            null => new MatEmptyState("server", T("Noch kein Server verbunden", "No server connected yet"),
                T("Gib die Adresse deines MatBiz-Servers ein und melde dich im Browser an.", "Enter the address of your MatBiz server and sign in in the browser."),
                Action("plug", T("Server verbinden", "Connect a server"), null)),
            { State: not ConnectionState.Connected } lost => new MatEmptyState("plug", ConnectionViews.Word(lost.State), ConnectionViews.Sentence(lost),
                Action("globe", T("Neu verbinden", "Reconnect"), lost.Id)),
            var open => WithOfflineNote(new MatEmptyState("briefcase", open.CompanyName.Length > 0 ? open.CompanyName : T("Keine Firma", "No company"),
                Session.Me is { Company: null } ? T("Dein Konto arbeitet noch in keiner Firma.", "Your account does not work in a company yet.") : _sentence!)),
        };
    }

    private static DockPanel WithOfflineNote(Control body)
    {
        var note = new OfflineNote();
        DockPanel.SetDock(note, Dock.Top);
        return new DockPanel { Children = { note, body } };
    }

    private Button Action(string icon, string text, Guid? connection)
    {
        ActionButton = new Button { Content = new MatIconLabel(icon, text) }.Themed("MatButton.Primary");
        ActionButton.Click += (_, _) => Ui.MainOf(this)?.ShowConnection(connection);
        return ActionButton;
    }
}
