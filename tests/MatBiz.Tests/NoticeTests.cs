using MatBiz.Contracts.Client;
using MatBiz.Contracts.Notifications;
using MatBiz.Contracts.Records;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Tests;

/// <summary>What comes up at the edge of the screen, and what does not.</summary>
public sealed class NoticeTests : SyncWorld, IDisposable
{
    private readonly List<Notice> _notices = [];

    public NoticeTests()
    {
        AppClock.Pin(new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local)));
        Notices.Shown += Remember;
    }

    public new void Dispose()
    {
        Notices.Shown -= Remember;
        base.Dispose();
    }

    [Fact]
    public async Task A_new_notification_comes_up_once_and_an_old_one_never()
    {
        await Open();
        Add("Schon da");
        await NoticeSources.LookAsync();
        Assert.Empty(_notices);
        var contact = Guid.NewGuid();
        var added = Add("Neuer Kontakt", new RecordRef("contacts.contact", contact));
        await NoticeSources.LookAsync();
        await NoticeSources.LookAsync();
        var notice = Assert.Single(_notices);
        Assert.Equal(("Neuer Kontakt", "contacts.contact", contact, added), (notice.Title, notice.Target!.Type, notice.Target.Id!.Value, notice.Target.Notification!.Value));

        await NoticeSources.MarkReadAsync(added);
        Assert.True(Biz.Notifications.Single(item => item.Id == added).IsRead);

        for (var number = 1; number <= 5; number++)
        {
            Add($"Meldung {number}");
        }

        await NoticeSources.LookAsync();
        Assert.Equal("5 neue Benachrichtigungen", _notices[^1].Title);
        Assert.Equal(2, _notices.Count);
    }

    [Fact]
    public async Task The_switch_ends_all_of_them()
    {
        await Open();
        await NoticeSources.LookAsync();
        SettingsService.Update(settings => settings with { ShowNotices = false });
        Add("Neu");
        await NoticeSources.LookAsync();
        Notices.Show(new Notice("Eingangsordner", "Ein Text"));
        Assert.Empty(_notices);
    }

    [Fact]
    public async Task A_server_that_is_away_for_longer_is_told_once()
    {
        await Open();
        await NoticeSources.LookAsync();
        Biz.GoOffline();
        await SyncService.SyncNowAsync();
        await NoticeSources.LookAsync();
        Assert.Empty(_notices); // a moment is no news
        await NoticeSources.LookAsync();
        await NoticeSources.LookAsync();
        Assert.Equal("Keine Verbindung", Assert.Single(_notices).Title);
    }

    private Guid Add(string title, RecordRef? record = null)
    {
        var id = Guid.NewGuid();
        Biz.Notifications.Add(new NotificationDto(id, title, null, "subscribed", "contacts.contact.created", "contacts", record, "bell", false, AppClock.UtcNow.AddSeconds(Biz.Notifications.Count), null));
        return id;
    }

    private void Remember(object? sender, Notice notice) => _notices.Add(notice);
}
