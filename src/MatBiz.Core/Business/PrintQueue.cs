using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>Something to print.</summary>
/// <param name="Title">What a person calls it ("Rechnung RE-2026-0431").</param>
/// <param name="Document">The document; null: it is none (labels).</param>
/// <param name="Work">Prints it. It changes nothing but paper.</param>
public sealed record PrintTask(string Title, Guid? Document, Func<CancellationToken, Task> Work);

/// <summary>A job that was not printed, and why.</summary>
public sealed record PrintFailure(PrintTask Task, string Reason);

/// <summary>
/// The jobs of this program, one after the other in the background: no window waits, and two documents never mix on a printer. A job that fails stays in <see cref="Failures"/> until somebody prints it
/// again or lets it go. Nothing here knows the server or changes a document.
/// </summary>
public static class PrintQueue
{
    private static readonly Lock Gate = new();
    private static readonly List<PrintTask> Waiting = [];
    private static readonly List<PrintFailure> Lost = [];
    private static Task _last = Task.CompletedTask;

    /// <summary>A job of the background failed (any thread).</summary>
    public static event EventHandler<PrintFailure>? Failed;

    /// <summary>The jobs or the failures are others (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>What is not printed yet, the running one first.</summary>
    public static IReadOnlyList<PrintTask> Jobs
    {
        get
        {
            lock (Gate)
            {
                return [.. Waiting];
            }
        }
    }

    public static IReadOnlyList<PrintFailure> Failures
    {
        get
        {
            lock (Gate)
            {
                return [.. Lost];
            }
        }
    }

    /// <summary>Prints it as soon as it is its turn. What goes wrong is told by <see cref="Failed"/>.</summary>
    public static void Enqueue(PrintTask job)
    {
        _ = RunQuietlyAsync(job);
    }

    /// <summary>The same for somebody who waits for it: what goes wrong comes back to them and stands in no list.</summary>
    /// <exception cref="BusinessException">It was not printed.</exception>
    public static Task RunAsync(PrintTask job)
    {
        ArgumentNullException.ThrowIfNull(job);
        Task turn;
        lock (Gate)
        {
            Waiting.Add(job);
            turn = _last = RunAfterAsync(_last, job);
        }

        Changed?.Invoke(null, EventArgs.Empty);
        return turn;
    }

    /// <summary>Prints a job that failed once more.</summary>
    public static void Retry(PrintFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        if (Drop(failure))
        {
            Enqueue(failure.Task);
        }
    }

    /// <summary>Nobody wants it printed any more. False: it is gone already.</summary>
    public static bool Drop(PrintFailure failure)
    {
        bool isGone;
        lock (Gate)
        {
            isGone = Lost.Remove(failure);
        }

        Changed?.Invoke(null, EventArgs.Empty);
        return isGone;
    }

    /// <summary>Every job so far is through.</summary>
    public static async Task SettledAsync()
    {
        while (true)
        {
            Task last;
            lock (Gate)
            {
                last = _last;
            }

            await last.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lock (Gate)
            {
                if (Waiting.Count == 0)
                {
                    return;
                }
            }
        }
    }

    /// <summary>Between two tests.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            Waiting.Clear();
            Lost.Clear();
            _last = Task.CompletedTask;
        }
    }

    private static async Task RunQuietlyAsync(PrintTask job)
    {
        try
        {
            await RunAsync(job).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // the printer asked for something, and the person closed that window
        }
        catch (BusinessException exception)
        {
            var failure = new PrintFailure(job, exception.Message);
            lock (Gate)
            {
                Lost.Add(failure);
            }

            Failed?.Invoke(null, failure);
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    private static async Task RunAfterAsync(Task before, PrintTask job)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        try
        {
            await job.Work(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not (BusinessException or OperationCanceledException))
        {
            Log.Error("A job was not printed", exception);
            throw new BusinessException(T("Das hat nicht geklappt, druck es noch einmal.", "That did not work, print it again."));
        }
        finally
        {
            lock (Gate)
            {
                Waiting.Remove(job);
            }

            Changed?.Invoke(null, EventArgs.Empty);
        }
    }
}
