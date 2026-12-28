using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>Something to print.</summary>
/// <param name="Title">What a person calls it ("Rechnung RE-2026-0431").</param>
/// <param name="Document">The document; null: it is none (labels).</param>
/// <param name="Work">Prints it. It changes nothing but paper.</param>
public sealed record PrintTask(string Title, Guid? Document, Func<CancellationToken, Task> Work)
{
    /// <summary>What this computer keeps of it until it is printed; null: nothing (labels).</summary>
    public PrintNote? Note { get; init; }

    /// <summary>Its title by now, where that may be known only later; null: <see cref="Title"/>.</summary>
    public Func<string>? TitleNow { get; init; }

    /// <summary>What a person calls it now.</summary>
    public string Name => TitleNow?.Invoke() ?? Title;
}

/// <summary>A document that waits for a printer, by its ids alone: the company and the words of it are in no file that outlives the program.</summary>
/// <param name="Connection">The connection to the server.</param>
/// <param name="Company">The company.</param>
/// <param name="Type">The type of the document: the settings of the printers go by it.</param>
/// <param name="Document">The document.</param>
public sealed record PrintNote(Guid Connection, Guid Company, string Type, Guid Document)
{
    /// <summary>The job: the same document can wait twice.</summary>
    public Guid Id { get; init; } = Guid.CreateVersion7();
}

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
    private static int _faults;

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

    /// <summary>So many jobs did not work since the start, also those somebody waited for: whoever waits for the queue compares it.</summary>
    public static int Faults => Volatile.Read(ref _faults);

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
    public static async Task RunAsync(PrintTask job)
    {
        ArgumentNullException.ThrowIfNull(job);
        try
        {
            await QueueAsync(job).ConfigureAwait(false);
        }
        finally
        {
            Forget(job);
        }
    }

    private static Task QueueAsync(PrintTask job)
    {
        if (job.Note is { } note)
        {
            Quietly(() => PrintStore.Save(note));
        }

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
        ArgumentNullException.ThrowIfNull(failure);
        bool isGone;
        lock (Gate)
        {
            isGone = Lost.Remove(failure);
        }

        if (isGone)
        {
            Forget(failure.Task);
        }

        Changed?.Invoke(null, EventArgs.Empty);
        return isGone;
    }

    /// <summary>
    /// The documents that waited when the program ended the last time. They stand among the <see cref="Failures"/> and wait for a person: one of them may lie in the printer already.
    /// </summary>
    /// <param name="make">Makes the job again; null: nobody can print it any more, and it is forgotten.</param>
    public static void Restore(Func<PrintNote, PrintTask?> make)
    {
        ArgumentNullException.ThrowIfNull(make);
        Quietly(() =>
        {
            foreach (var note in PrintStore.All())
            {
                if (make(note) is not { } job)
                {
                    PrintStore.Delete(note.Id);
                    continue;
                }

                lock (Gate)
                {
                    if (!Waiting.Concat(Lost.Select(failure => failure.Task)).Any(known => known.Note?.Id == note.Id))
                    {
                        Lost.Add(new PrintFailure(job, T("Beim letzten Mal hat es nicht geklappt.", "It did not work last time.")));
                    }
                }
            }
        });
        Changed?.Invoke(null, EventArgs.Empty);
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
        ArgumentNullException.ThrowIfNull(job);
        try
        {
            await QueueAsync(job).ConfigureAwait(false);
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

    /// <summary>It is printed, or nobody wants it any more.</summary>
    private static void Forget(PrintTask job)
    {
        if (job.Note is { } note)
        {
            Quietly(() => PrintStore.Delete(note.Id));
        }
    }

    /// <summary>A disk that is full must not keep anybody from printing.</summary>
    private static void Quietly(Action keep)
    {
        try
        {
            keep();
        }
        catch (Exception exception) when (exception is System.Data.Common.DbException or IOException or FormatException or InvalidOperationException)
        {
            Log.Warning($"What waits for a printer is not kept: {exception.GetType().Name}");
        }
    }

    private static async Task RunAfterAsync(Task before, PrintTask job)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        try
        {
            await job.Work(CancellationToken.None).ConfigureAwait(false);
            Forget(job); // before anybody hears that it is through: MatBiz may end at once then
        }
        catch (OperationCanceledException)
        {
            Forget(job);
            throw;
        }
        catch (BusinessException)
        {
            Interlocked.Increment(ref _faults);
            throw;
        }
        catch (Exception exception)
        {
            Interlocked.Increment(ref _faults);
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
