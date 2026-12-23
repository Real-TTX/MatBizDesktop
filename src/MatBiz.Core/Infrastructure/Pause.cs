namespace MatBiz.Core.Infrastructure;

/// <summary>Every wait of the sync and of a change that is sent again. The tests decide how long one lasts, so none of them waits for real time.</summary>
internal static class Pause
{
    /// <summary>Tests: in place of the real wait (null: the clock).</summary>
    internal static Func<TimeSpan, CancellationToken, Task>? ForTests { get; set; }

    public static Task WaitAsync(TimeSpan time, CancellationToken ct) => ForTests?.Invoke(time, ct) ?? Task.Delay(time, ct);
}
