namespace MatBiz.Core.Business;

/// <summary>Where a click on a notice leads; null everywhere: to the window.</summary>
/// <param name="Type">The kind of the record (<c>invoicing.invoice</c>).</param>
/// <param name="Id">The record.</param>
/// <param name="Href">A page of the server, when it is no record.</param>
/// <param name="Notification">The notification of the server it stands for: opened, it is read.</param>
public sealed record NoticeTarget(string? Type = null, Guid? Id = null, string? Href = null, Guid? Notification = null);

/// <summary>Something somebody did not cause and should hear of. Never with a secret.</summary>
public sealed record Notice(string Title, string Text, bool IsWarning = false, NoticeTarget? Target = null);

/// <summary>
/// What comes up at the edge of the screen: new notifications of the server, what became of the incoming folder, a print that failed, a lost connection. Only for what the person did not just do
/// themselves; that the page says. The switch "Hinweise anzeigen" ends all of them.
/// </summary>
public static class Notices
{
    /// <summary>A notice is to be shown (any thread); the program draws it.</summary>
    public static event EventHandler<Notice>? Shown;

    public static void Show(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (SettingsService.Get().ShowNotices)
        {
            Shown?.Invoke(null, notice);
        }
    }
}
