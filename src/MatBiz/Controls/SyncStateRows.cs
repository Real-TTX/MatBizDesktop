using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Pages;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// The foot of the menu: the server MatBiz works with ("Verbunden mit …", "Ohne Verbindung zu …") and when it was synced last ("Abgeglichen vor 12 Sekunden"), which counts on while it is seen. In
/// the folded menu the icon with its dot stays, the words are its tooltip; the narrow one has the short words ("Vor 12 Sekunden"). Without a connection there is nothing.
/// </summary>
public sealed class SyncStateRows : UserControl
{
    /// <summary>So wide the foot has to be for "Abgeglichen vor 12 Sekunden"; in the menu of a small window it is not.</summary>
    private const double RoomForAll = 210;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Ellipse _dot = new() { Width = 9, Height = 9, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -3, -2) };
    private readonly TextBlock _state = Words();
    private readonly TextBlock _host = Words();
    private readonly TextBlock _synced = Words();
    private readonly StackPanel _server;
    private readonly StackPanel _words;
    private readonly Grid _syncedRow;
    private readonly StackPanel _rows;
    private readonly MatIcon _draftsIcon = Icon("upload");
    private readonly TextBlock _drafts = Words();
    private (int Count, bool IsUnclear) _lost; // what waits while nobody is signed in
    private bool _isFolded;

    public SyncStateRows()
    {
        var server = Icon("server");
        _dot.Use(Shape.StrokeProperty, "Mat.Surface");
        _dot.StrokeThickness = 1;
        _host.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _words = new StackPanel { Children = { _state, _host }, VerticalAlignment = VerticalAlignment.Center };
        _server = new StackPanel { Children = { Row(new Panel { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center, Children = { server, _dot } }, _words) } };
        _syncedRow = Row(Icon("refresh"), _synced);
        DraftsButton = new Button
        {
            Content = Row(_draftsIcon, _drafts), Padding = new Thickness(5, 4), Margin = new Thickness(-5, -2, 0, -4), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, IsVisible = false,
        }.Themed("MatButton.Ghost");
        DraftsButton.Click += (_, _) => Ui.MainOf(this)?.ShowOutbox();
        _rows = new StackPanel { Spacing = 8, Margin = new Thickness(13, 8, 8, 8), Children = { _server, _syncedRow, DraftsButton } };
        Content = _rows;
        _timer.Tick += (_, _) => Refresh();
        SizeChanged += (_, e) =>
        {
            if ((e.PreviousSize.Width < RoomForAll) != (e.NewSize.Width < RoomForAll))
            {
                Load();
            }
        };
        Ui.WhileShown(this, Subscribe, Unsubscribe, Look);
    }

    /// <summary>The menu is a rail: only the icon is seen.</summary>
    public bool IsFolded
    {
        get => _isFolded;
        set
        {
            _isFolded = value;
            Load();
        }
    }

    /// <summary>What stands there, both rows; empty without a connection.</summary>
    internal string Text { get; private set; } = "";

    internal string? DotColour { get; private set; }

    /// <summary>"3 Entwürfe warten": the page of the drafts that are not at the server. Only there while there are some, red when one needs the person.</summary>
    internal Button DraftsButton { get; }

    /// <summary>What it says; null while it is hidden.</summary>
    internal string? DraftsText => DraftsButton.IsVisible ? _drafts.Text : null;

    internal bool AreDraftsStuck { get; private set; }

    /// <summary>The time goes on (the timer; the tests).</summary>
    internal void Refresh()
    {
        if (IsEffectivelyVisible)
        {
            Load();
        }
    }

    private void Subscribe()
    {
        SyncService.StatusChanged += OnChanged;
        ConnectionService.Changed += OnChanged;
        Session.Changed += OnChanged;
        Outbox.Changed += OnChanged;
        _timer.Start();
    }

    private void Unsubscribe()
    {
        _timer.Stop();
        SyncService.StatusChanged -= OnChanged;
        ConnectionService.Changed -= OnChanged;
        Session.Changed -= OnChanged;
        Outbox.Changed -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Look);

    /// <summary>The drafts of a connection nobody is signed in at are counted once for every change, not every second.</summary>
    private async void Look()
    {
        var counting = OutboxViews.CountWhileLostAsync();
        _lost = counting.IsCompleted ? counting.Result : _lost;
        Load();
        if (!counting.IsCompleted)
        {
            _lost = await counting;
            Load();
        }
    }

    private void Load()
    {
        var status = SyncService.Status;
        var connection = ConnectionService.Current;
        _rows.IsVisible = status.State != SyncState.None && connection is not null;
        if (!_rows.IsVisible)
        {
            (Text, DotColour) = ("", null);
            return;
        }

        DotColour = SyncViews.Dot(connection, status);
        _dot.Use(Shape.FillProperty, DotColour!);
        _state.Text = status switch
        {
            { State: SyncState.Lost } => T("Nicht angemeldet bei", "Not signed in at"),
            { State: SyncState.Offline } => T("Ohne Verbindung zu", "No connection to"),
            { State: SyncState.Syncing, CanWrite: false } => T("Verbinde mit", "Connecting to"),
            _ => T("Verbunden mit", "Connected to"),
        };
        _host.Text = status.Host;
        var ago = status.LastSync is { } last ? Formats.Ago(last) : null;
        var synced = status switch
        {
            { State: SyncState.Lost } => "",
            { IsCacheBroken: true } => T("Cache gestört", "Cache out of order"),
            { State: SyncState.Syncing, CanWrite: true } => T("Wird abgeglichen …", "Syncing …"),
            _ when ago is not null => F("Abgeglichen {0}", "Synced {0}", ago),
            { State: SyncState.Offline, IsFilling: true } => T("Noch nicht vollständig", "Not complete yet"),
            { State: SyncState.Offline } => T("Noch nie abgeglichen", "Never synced"),
            _ => T("Wird abgeglichen …", "Syncing …"),
        };
        _words.IsVisible = !IsFolded;
        _syncedRow.IsVisible = !IsFolded && synced.Length > 0;
        _synced.Text = Bounds.Width < RoomForAll && ago is not null && synced.EndsWith(ago, StringComparison.Ordinal) ? char.ToUpper(ago[0], CultureInfo.CurrentCulture) + ago[1..] : synced;
        Text = $"{_state.Text} {_host.Text}" + (synced.Length > 0 ? $"\n{synced}" : "");
        ShowDrafts();
        ToolTip.SetTip(_server, Text); // a long name of a server ends in dots
        AutomationProperties.SetName(this, Text.Replace("\n", ", ", StringComparison.Ordinal));
    }

    private void ShowDrafts()
    {
        var entries = Outbox.Entries();
        var isLost = SyncService.Status.State == SyncState.Lost && (_lost.Count > 0 || _lost.IsUnclear);
        var count = isLost ? _lost.Count : entries.Count;
        var isTroubled = isLost || Outbox.Trouble is not null;
        DraftsButton.IsVisible = count > 0 || isTroubled;
        AreDraftsStuck = isTroubled || entries.Any(entry => !entry.IsWaiting);
        _drafts.IsVisible = !IsFolded;
        _drafts.Text = count > 0 ? OutboxViews.CountText(count) : OutboxViews.Title;
        _drafts.Use(TextBlock.ForegroundProperty, AreDraftsStuck ? "Mat.DangerText" : "Mat.Text");
        _draftsIcon.Icon = AreDraftsStuck ? "alert" : "upload";
        _draftsIcon.Use(MatIcon.ForegroundProperty, AreDraftsStuck ? "Mat.DangerText" : "Mat.TextMuted");
        var name = isLost ? $"{_drafts.Text}, {T("melde dich neu an", "sign in again")}" : AreDraftsStuck && entries.Count > 0 ? $"{_drafts.Text}, {T("einer braucht dich", "one needs you")}" : _drafts.Text;
        ToolTip.SetTip(DraftsButton, name);
        AutomationProperties.SetName(DraftsButton, name);
    }

    private static TextBlock Words()
    {
        var text = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        text.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        return text;
    }

    private static MatIcon Icon(string name)
    {
        var icon = new MatIcon { Icon = name, Size = 18, VerticalAlignment = VerticalAlignment.Center };
        icon.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        return icon;
    }

    private static Grid Row(Control icon, Control words)
    {
        Grid.SetColumn(words, 1);
        words.Margin = new Thickness(12, 0, 0, 0);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { icon, words } };
    }
}
