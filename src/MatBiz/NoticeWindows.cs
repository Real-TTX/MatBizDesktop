using MatBiz.Core.Business;
using MatDesktop;

namespace MatBiz;

/// <summary>Draws the notices of <see cref="Notices"/> at the edge of the screen; a click opens what they are about.</summary>
internal static class NoticeWindows
{
    private static Action<Action<MainWindow>>? _window;

    /// <summary>Tests: in place of a window on the screen, with what a click does.</summary>
    internal static Action<Notice, Action>? ForTests { get; set; }

    /// <param name="window">Shows the main window and does something with it.</param>
    public static void Start(Action<Action<MainWindow>> window)
    {
        _window = window;
        Notices.Shown -= OnShown;
        Notices.Shown += OnShown;
    }

    public static void Stop()
    {
        Notices.Shown -= OnShown;
        _window = null;
    }

    private static void OnShown(object? sender, Notice notice) => Ui.Post(() =>
    {
        void Open() => _window?.Invoke(window => OpenIn(window, notice.Target));
        if (ForTests is { } show)
        {
            show(notice, Open);
        }
        else if (_window is not null)
        {
            MatNotification.Show(notice.Title, notice.Text, notice.IsWarning, Open);
        }
    });

    private static void OpenIn(MainWindow window, NoticeTarget? target)
    {
        if (target is { Type: { } type, Id: { } id })
        {
            window.Sides.Show(type, id); // where it stands already, or here
        }
        else if (target?.Href is { } href)
        {
            window.OpenHref(href);
        }

        if (target?.Notification is { } notification)
        {
            _ = NoticeSources.MarkReadAsync(notification);
        }
    }
}
