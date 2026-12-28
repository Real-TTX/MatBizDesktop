using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;

namespace MatBiz.Platform;

/// <summary>
/// "Beim Ausstellen drucken" when the answer got lost: nobody knows then whether the document is issued. As soon as it is, this asks whether it was the attempt of this computer. The same call goes once
/// more under the same key: the server repeats its yes to the one it did, and says no to one it never did, for the document is another one by then. So a document is printed once, and never one that
/// somebody else issued.
/// </summary>
internal static class IssueWatch
{
    private static readonly Lock Gate = new();
    private static readonly List<Entry> Open = [];

    private sealed record Entry(string Type, Guid Id, WriteAttempt Attempt, Func<Task> Repeat)
    {
        private int _isAsked;

        /// <summary>The server is asked now. False: it is already.</summary>
        public bool Begin() => Interlocked.Exchange(ref _isAsked, 1) == 0;

        public void End() => Interlocked.Exchange(ref _isAsked, 0);
    }

    /// <summary>An issue did not come to an end. Does nothing when the server clearly said no.</summary>
    /// <param name="type">The type of the document.</param>
    /// <param name="id">The document.</param>
    /// <param name="attempt">The attempt it was sent with.</param>
    /// <param name="repeat">The very same call.</param>
    public static void Follow(string type, Guid id, WriteAttempt attempt, Func<Task> repeat)
    {
        if (attempt.State == AttemptState.Settled)
        {
            return;
        }

        lock (Gate)
        {
            if (Open.Count == 0)
            {
                Cache.Changed += OnRecords;
            }

            Open.RemoveAll(entry => entry.Attempt == attempt);
            Open.Add(new Entry(type, id, attempt, repeat));
        }

        Look(); // the stream may have been faster than the end of the call
    }

    /// <summary>The person pressed again and the server said yes: that one prints.</summary>
    public static void Drop(Guid id) => Remove(entry => entry.Id == id);

    /// <summary>Between two tests.</summary>
    internal static void Reset() => Remove(_ => true);

    private static bool Remove(Predicate<Entry> which)
    {
        lock (Gate)
        {
            if (Open.RemoveAll(which) == 0)
            {
                return false;
            }

            if (Open.Count == 0)
            {
                Cache.Changed -= OnRecords;
            }

            return true;
        }
    }

    private static void OnRecords(object? sender, CacheChangedEventArgs e) => Look();

    private static void Look()
    {
        List<Entry> open;
        lock (Gate)
        {
            open = [.. Open];
        }

        foreach (var entry in open.Where(entry => DocumentService.RowOf(entry.Id) is { Phase: DocumentPhase.Issued }))
        {
            if (entry.Begin())
            {
                _ = Task.Run(() => AskAsync(entry));
            }
        }
    }

    private static async Task AskAsync(Entry entry)
    {
        try
        {
            await entry.Repeat();
            if (Remove(open => open == entry))
            {
                Printing.AfterIssue(entry.Type, entry.Id);
            }
        }
        catch (BusinessException) when (entry.Attempt.State == AttemptState.Settled)
        {
            Remove(open => open == entry); // it was somebody else
        }
        catch (BusinessException)
        {
            entry.End(); // the server is away: the next record that comes from it asks again
        }
    }
}
