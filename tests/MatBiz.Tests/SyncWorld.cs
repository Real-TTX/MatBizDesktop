using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Tests;

/// <summary>A computer signed in at a server with notes, and the waits of the sync in the hand of the test: none lasts, each is written down.</summary>
public abstract class SyncWorld : IDisposable
{
    protected const string Server = "https://biz.example.com";
    protected const string OtherServer = "https://erp.example.org";

    private readonly TestData _data = new();
    private readonly List<TimeSpan> _pauses = [];
    private TaskCompletionSource _pause = new();

    protected SyncWorld()
    {
        Biz = new FakeMatBiz();
        FakeNotes.Register();
        Pause.ForTests = WaitAsync;
        SyncService.StatusChanged += Note;
    }

    private protected FakeMatBiz Biz { get; }

    private protected FakeNotes Notes => Biz.Notes();

    /// <summary>What happens in the moment before a change is sent again.</summary>
    protected Action? BeforeRepeat { get; set; }

    /// <summary>Every state the pages were told, one after the other without repetitions.</summary>
    protected List<SyncState> States { get; } = [];

    /// <summary>The waits between two syncs, as they were asked for.</summary>
    protected IReadOnlyList<TimeSpan> Pauses
    {
        get
        {
            lock (_pauses)
            {
                return [.. _pauses];
            }
        }
    }

    public void Dispose()
    {
        SyncService.StatusChanged -= Note;
        _data.Dispose();
        Biz.Dispose();
        GC.SuppressFinalize(this);
    }

    protected Task<Connection> SignIn(string server = Server) => SignIn(null, server);

    protected async Task<Connection> SignIn(Guid? id, string server = Server)
    {
        var progress = new Report<MatDeviceStart>(_ => Biz.Approve());
        return Assert.IsType<Connection>(await (id is { } known
            ? ConnectionService.ReconnectAsync(known, server, _ => { }, progress)
            : ConnectionService.ConnectAsync(server, _ => { }, progress)));
    }

    /// <summary>Signed in and everything of the server here.</summary>
    protected async Task<Connection> Open()
    {
        var connection = await SignIn();
        SyncService.Start();
        Assert.True(await SyncService.SyncNowAsync());
        return connection;
    }

    /// <summary>The program ends and starts again: only what is stored is left.</summary>
    protected static async Task Restart()
    {
        await SyncService.StopAsync();
        Session.Reset();
        Database.Close();
        Outbox.Reset();
        SyncService.Start();
        await ConnectionService.OpenLastAsync();
    }

    /// <summary>The time until the next sync is over.</summary>
    protected void EndPause()
    {
        lock (_pauses)
        {
            _pause.TrySetResult();
        }
    }

    protected static string FileOf(Connection connection, Guid? company = null) => CacheStore.FileOf(connection.Id, company ?? SampleCompany.Id);

    protected static List<string> Titles() => [.. Cache.All<NoteDto>().Select(note => note.Title).Order()];

    protected static async Task Until(Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string what = "")
    {
        for (var round = 0; round < 500 && !condition(); round++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "It never came to: " + what);
    }

    private Task WaitAsync(TimeSpan time, CancellationToken ct)
    {
        if (time < TimeSpan.FromSeconds(3))
        {
            BeforeRepeat?.Invoke();
            return Task.CompletedTask; // a change that is sent again
        }

        lock (_pauses)
        {
            _pauses.Add(time);
            _pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _pause.Task.WaitAsync(ct);
        }
    }

    private void Note(object? sender, EventArgs e)
    {
        lock (States)
        {
            var state = SyncService.Status.State;
            if (States.Count == 0 || States[^1] != state)
            {
                States.Add(state);
            }
        }
    }
}
