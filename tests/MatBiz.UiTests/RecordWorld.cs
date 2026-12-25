using Avalonia.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Dialogs;
using MatBiz.Pages;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>The window with the contacts and items of the sample company behind it, connected to a server in memory (<see cref="FakeMatBiz"/>), for the tests of their pages.</summary>
public abstract class RecordWorld : IDisposable
{
    private protected const string Server = "https://biz.example.com";
    private protected static readonly Guid Hotel = SampleCompany.IdOf(SampleCompany.Hafenblick);
    private protected static readonly Guid Turntable = SampleCompany.IdOf(SampleCompany.Turntable);

    private protected readonly TestData Data = new();
    private protected readonly FakeMatBiz Biz = new() { MoreModules = [] };

    protected RecordWorld()
    {
        AppClock.Pin(new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local)));
        ModulePages.RegisterKinds();
        ModulePages.Register();
        Biz.Records().AddSample();
    }

    public virtual void Dispose()
    {
        GC.SuppressFinalize(this);
        Data.Dispose();
        Biz.Dispose();
    }

    private protected async Task<MainWindow> OpenAsync()
    {
        Assert.NotNull(await ConnectionService.ConnectAsync(Server, _ => { }, new Approval(Biz)));
        SyncService.Start();
        Lookups.Start();
        Assert.True(await SyncService.SyncNowAsync());
        var window = await TestData.WindowAsync();
        await TestData.UntilAsync(() => !window.IsLoading && window.Model.Find(ContactPages.Key) is not null && Lookups.Units().Count > 0);
        return window;
    }

    private protected static async Task<T> ShowAsync<T>(MainWindow window, string key)
    {
        window.Show(key);
        await SettledAsync(window);
        return Assert.IsType<T>(window.CurrentPage);
    }

    private protected static async Task SettledAsync(MainWindow window)
    {
        await TestData.SettleAsync(3);
        await TestData.UntilAsync(() => !window.IsLoading);
    }

    private protected static async Task AnswerAsync(bool confirmed)
    {
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        ConfirmDialog.Current!.Answer(confirmed);
        await TestData.SettleAsync(4);
    }

    private protected static List<string> VisibleTabs(TabControl tabs) => [.. tabs.Items.OfType<TabItem>().Where(tab => tab.IsVisible).Select(tab => (string)tab.Header!)];

    /// <summary>The person allows this computer as soon as the code is shown.</summary>
    private sealed class Approval(FakeMatBiz biz) : IProgress<MatDeviceStart>
    {
        public void Report(MatDeviceStart value) => biz.Approve();
    }
}
