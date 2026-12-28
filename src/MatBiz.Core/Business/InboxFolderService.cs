using System.Security.Cryptography;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Purchasing;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>What the incoming folder of the open company is doing.</summary>
public enum InboxState
{
    /// <summary>No company is open, or it does not buy with MatBiz.</summary>
    None = 0,

    /// <summary>The person may not bring in invoices of suppliers.</summary>
    NoRight = 1,

    /// <summary>It is switched off.</summary>
    Off = 2,

    /// <summary>The folder is not there (a network share that is away).</summary>
    FolderMissing = 3,

    /// <summary>The server is away: the files stay where they are.</summary>
    Offline = 4,

    /// <summary>It waits for the next file.</summary>
    Watching = 5,
}

/// <summary>A file that stays where it is, and why.</summary>
public sealed record InboxFile(string Name, string Reason);

/// <summary>What the settings show of the incoming folder.</summary>
/// <param name="State">What it is doing.</param>
/// <param name="LastRun">When it was looked through the last time; null: never.</param>
/// <param name="Left">The files that are still there.</param>
public sealed record InboxStatus(InboxState State, DateTimeOffset? LastRun = null, IReadOnlyList<InboxFile>? Left = null);

/// <summary>What one pass did.</summary>
/// <param name="Taken">The files the server made a draft of, with the draft.</param>
/// <param name="Known">The ones it had already.</param>
/// <param name="Refused">The ones it does not want, with its sentence.</param>
/// <param name="Left">The ones that stay for the next pass.</param>
public sealed record InboxReport(IReadOnlyList<(string Name, Guid Document)> Taken, IReadOnlyList<string> Known, IReadOnlyList<InboxFile> Refused, IReadOnlyList<InboxFile> Left)
{
    internal static InboxReport Nothing { get; } = new([], [], [], []);

    public bool IsEmpty => Taken.Count + Known.Count + Refused.Count == 0;

    /// <summary>For somebody who sent several files at once: what arrived, and then each one that did not, with its reason.</summary>
    /// <param name="most">So many are named.</param>
    public string Told(int most = 5)
    {
        List<InboxFile> not = [.. Refused, .. Left];
        List<string> lines = [.. not.Take(most).Select(file => $"{file.Name}: {file.Reason}")];
        if ((this with { Refused = [] }).Text is { Length: > 0 } arrived)
        {
            lines.Insert(0, arrived);
        }

        if (not.Count > most)
        {
            lines.Add(F("und {0} weitere", "and {0} more", not.Count - most));
        }

        return string.Join('\n', lines);
    }

    /// <summary>What became of the files in one sentence.</summary>
    public string Text => string.Join(' ', new[]
    {
        Taken.Count switch { 0 => null, 1 => F("„{0}“ ist als Entwurf angekommen.", "“{0}” arrived as a draft.", Taken[0].Name), var count => F("{0} Rechnungen sind als Entwurf angekommen.", "{0} invoices arrived as drafts.", count) },
        Known.Count switch { 0 => null, 1 => F("„{0}“ war schon da.", "“{0}” was there already.", Known[0]), var count => F("{0} waren schon da.", "{0} were there already.", count) },
        Refused.Count switch { 0 => null, 1 => F("„{0}“ wurde abgelehnt: {1}", "“{0}” was refused: {1}", Refused[0].Name, Refused[0].Reason), var count => F("{0} Dateien wurden abgelehnt.", "{0} files were refused.", count) },
    }.OfType<string>());
}

/// <summary>
/// A folder whose files go to the server as invoices of suppliers: whoever scans paper or saves an attachment puts it there, and the server makes a draft of it. It belongs to one company of one
/// connection and works only while that is open and MatBiz runs.
/// <para>A file is never deleted and never written to. It leaves the folder only after a clear answer: yes, or already there → <c>Erledigt/2026-12</c>; no → <c>Fehler</c>, with the sentence of the
/// server beside it. Without one it stays. What was sent is written down before (<see cref="InboxStore"/>) and always sent with the same key, so a program that ends in the middle, or an answer that
/// got lost, never makes a second draft.</para>
/// </summary>
public static class InboxFolderService
{
    /// <summary>The server takes no bigger file, however it is set up.</summary>
    public const long LargestFile = 95L * 1024 * 1024;

    /// <summary>A network share does not always tell of a new file, so the folder is looked through this often as well.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    /// <summary>A file that is as it was for so long is not being written any more.</summary>
    internal static readonly TimeSpan Settling = TimeSpan.FromSeconds(2);

    /// <summary>A file that does not look finished is sent all the same when it is as it was for so long: some programs write such ones.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);

    /// <summary>After so many files the server failed at, it has a problem of its own.</summary>
    private const int MostFaults = 3;

    /// <summary>The shortest time between two passes: whatever tells of the folder, it is never looked through without a rest.</summary>
    internal static readonly TimeSpan Rest = TimeSpan.FromSeconds(2);

    private const string Import = "purchasing/invoices/import";

    private static readonly SemaphoreSlim Turn = new(1, 1);
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, (FileState File, DateTimeOffset Since)> Unfinished = new(PathNames);
    private static readonly Dictionary<string, (int Times, DateTimeOffset NotBefore)> Failing = new(StringComparer.Ordinal);
    private static CancellationTokenSource? _stop;
    private static TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static FileSystemWatcher? _watcher;
    private static string? _watched;
    private static DateTimeOffset _deafUntil; // the watcher failed: until then only the clock leads to the folder
    private static CancellationTokenSource? _pass; // the pass that runs
    private static int _drops;
    private static InboxStatus _status = new(InboxState.None);
    private static (Guid?, Guid?, string?) _place;
    private static (InboxState, (Guid?, Guid?, string?)) _told;

    /// <summary>Files somebody dropped onto a page are on their way, or wait for their turn. When the program ends, nobody sends the rest of them.</summary>
    public static bool IsSending => Volatile.Read(ref _drops) > 0;

    /// <summary>The status is another one (any thread).</summary>
    public static event EventHandler? StatusChanged;

    private static StringComparer PathNames => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>How a folder is listened at; the tests put one in its place that fails.</summary>
    internal static Func<string, FileSystemWatcher> NewWatcher { get; set; } = path => new FileSystemWatcher(path);

    /// <summary>Where the files go that are through.</summary>
    public static string DoneFolder => T("Erledigt", "Done");

    /// <summary>Where the files go that the server refused.</summary>
    public static string ErrorFolder => T("Fehler", "Errors");

    /// <summary>The company buys with MatBiz: only then the settings show the folder.</summary>
    public static bool IsOffered => Session.HasModule("purchasing");

    public static bool IsAllowed => Session.Can(PurchasingRights.InvoicesWrite);

    /// <summary>What it is doing now, asked anew for everything but the files.</summary>
    public static InboxStatus Status
    {
        get
        {
            var state = StateNow();
            lock (Gate)
            {
                return _place != PlaceNow() || state is not (InboxState.Watching or InboxState.Offline) ? new InboxStatus(state, LastRun()) // what is remembered belongs to another folder
                    : new InboxStatus(state == InboxState.Watching && _status.State == InboxState.FolderMissing ? InboxState.FolderMissing : state, LastRun(), _status.Left);
            }
        }
    }

    /// <summary>The folder of the open company; null: none was chosen yet.</summary>
    public static InboxFolder? Folder => Session.ConnectionId is { } connection && Session.Company?.Id is { } company
        ? SettingsService.Get().InboxFolders.FirstOrDefault(known => known.Connection == connection && known.Company == company) : null;

    /// <summary>How many files in a folder would go up at once: a person chooses the wrong one easily.</summary>
    public static int CountIn(string path)
    {
        try
        {
            return Look(path).Count;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Chooses the folder of the open company, or switches it on and off.</summary>
    /// <exception cref="BusinessException">The folder is not there, or another company has it: its invoices would come into the wrong books.</exception>
    public static void Set(string path, bool isOn)
    {
        if (Session.ConnectionId is not { } connection || Session.Company?.Id is not { } company)
        {
            throw new BusinessException(T("Verbinde MatBiz zuerst mit einem Server.", "Connect MatBiz to a server first."));
        }

        if (!IsAllowed)
        {
            throw new BusinessException(WriteAccess.NoRight);
        }

        var known = ConnectionService.List().Select(each => each.Id).ToHashSet();
        var others = SettingsService.Get().InboxFolders.Where(folder => known.Contains(folder.Connection) && (folder.Connection, folder.Company) != (connection, company)).ToList();
        if (isOn)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                throw new BusinessException(T("Diesen Ordner gibt es nicht.", "This folder doesn’t exist."), nameof(InboxFolder.Path));
            }

            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (others.Any(folder => PathNames.Equals(folder.Path, path)))
            {
                throw new BusinessException(T("Diesen Ordner benutzt schon eine andere Firma.", "Another company uses this folder already."), nameof(InboxFolder.Path));
            }
        }

        SettingsService.Update(settings => settings with { InboxFolders = [.. others, new InboxFolder { Connection = connection, Company = company, Path = path, IsOn = isOn }] });
        lock (Gate)
        {
            _ = _pass?.CancelAsync(); // it was begun for another choice: no file goes up for that one any more
        }

        Wake();
    }

    // ---------------------------------------------------------------------------------------------------------------- watching

    /// <summary>Begins to watch; from then on it follows the open company and the settings.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_stop is not null)
            {
                return;
            }

            _stop = new CancellationTokenSource();
        }

        Session.Changed += OnChanged;
        SettingsService.Changed += OnSettings;
        SyncService.StatusChanged += OnChanged;
        var stop = _stop.Token;
        _ = Task.Run(() => LoopAsync(stop), CancellationToken.None);
    }

    /// <summary>Ends it. It waits for nothing: a file that is on its way is recognised at the next start.</summary>
    public static void Stop()
    {
        CancellationTokenSource? stop;
        lock (Gate)
        {
            (stop, _stop) = (_stop, null);
        }

        if (stop is null)
        {
            return;
        }

        Session.Changed -= OnChanged;
        SettingsService.Changed -= OnSettings;
        SyncService.StatusChanged -= OnChanged;
        stop.Cancel();
        Watch(null);
    }

    /// <summary>Looks through the folder now, also at the files that did not work a moment ago.</summary>
    public static Task<InboxReport> LookAgainAsync(CancellationToken ct = default)
    {
        lock (Gate)
        {
            Failing.Clear();
        }

        return RunOnceAsync(ct);
    }

    /// <summary>One pass through the folder of the open company.</summary>
    public static async Task<InboxReport> RunOnceAsync(CancellationToken ct = default)
    {
        await Turn.WaitAsync(ct).ConfigureAwait(false);
        using var change = new CancellationTokenSource();
        try
        {
            lock (Gate)
            {
                _pass = change; // before the setting is read, so no change of it is missed
            }

            var state = StateNow();
            if (state != InboxState.Watching || Session.Access is not { Company: { } company } access || Folder is not { } folder)
            {
                Tell(state, null);
                return InboxReport.Nothing;
            }

            bool IsStill() => !change.IsCancellationRequested && Session.IsCurrent(access.Client) && Session.Company?.Id == company && Folder is { IsOn: true } now && PathNames.Equals(now.Path, folder.Path);

            InboxReport report;
            try
            {
                report = await Task.Run(() => PassAsync(access, company, folder.Path, IsStill, change.Token, ct), ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Info($"The incoming folder cannot be read: {exception.GetType().Name}");
                Tell(InboxState.FolderMissing, null);
                return InboxReport.Nothing;
            }

            if (IsStill())
            {
                InboxStore.SaveRun(access.ConnectionId, company, AppClock.UtcNow);
                Tell(InboxState.Watching, report.Left);
            }
            else
            {
                Tell(StateNow(), null); // what is left lies in a folder that is not the one of now
            }

            Announce(report);
            return report;
        }
        finally
        {
            lock (Gate)
            {
                _pass = null;
            }

            Turn.Release();
        }
    }

    /// <summary>
    /// Files somebody drops onto a page: they go the same way, and stay where they are. Nobody tries one of them again later, so the report names each one that was not sent, and why.
    /// </summary>
    /// <exception cref="BusinessException">Nothing can be sent now.</exception>
    public static async Task<InboxReport> SendAsync(IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!IsOffered || !IsAllowed)
        {
            throw new BusinessException(WriteAccess.NoRight);
        }

        if (!SyncService.CanWrite || Session.Access is not { Company: { } company } access)
        {
            throw new BusinessException(ApiErrors.Offline);
        }

        Interlocked.Increment(ref _drops); // before its turn comes: a pass may run
        try
        {
            await Turn.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => DropAsync(access, company, paths, ct), ct).ConfigureAwait(false);
            }
            finally
            {
                Turn.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _drops);
        }
    }

    private static async Task<InboxReport> DropAsync(ServerAccess access, Guid company, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var pass = new Pass();
        foreach (var path in paths)
        {
            if (!IsInvoice(path) || !File.Exists(path))
            {
                pass.Left.Add(new InboxFile(Path.GetFileName(path), T("Nur PDF- und XML-Dateien gehen.", "Only PDF and XML files work.")));
            }
            else if (pass.IsOver || !Session.IsCurrent(access.Client) || Session.Company?.Id != company)
            {
                pass.Left.Add(new InboxFile(Path.GetFileName(path), pass.IsOver ? pass.WhyOver : T("Inzwischen ist eine andere Firma offen.", "Another company is open by now.")));
            }
            else
            {
                await TakeQuietlyAsync(access, company, new FileInfo(path), null, pass, () => true, ct).ConfigureAwait(false);
            }
        }

        return pass.Report;
    }

    /// <summary>Between two tests: nothing is remembered but what stands on the disk.</summary>
    internal static void Reset()
    {
        Stop();
        lock (Gate)
        {
            Unfinished.Clear();
            Failing.Clear();
            (_status, _place, _told, _deafUntil) = (new InboxStatus(InboxState.None), default, default, default);
        }
    }

    private static async Task LoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            Task wake;
            lock (Gate)
            {
                _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); // what comes from here on is another pass
                wake = _wake.Task;
            }

            try
            {
                Watch(StateNow() is InboxState.Watching or InboxState.Offline ? Folder?.Path : null);
                await RunOnceAsync(stop).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.Error("The incoming folder was not looked through", exception); // the next pass may work
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }

            using var pause = CancellationTokenSource.CreateLinkedTokenSource(stop);
            await Pause.WaitAsync(Rest, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await Task.WhenAny(Pause.WaitAsync(Interval, pause.Token), wake).ConfigureAwait(false);
            await pause.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Listens at a folder; null: at none. One that is away is tried again with the next pass.</summary>
    private static void Watch(string? path)
    {
        lock (Gate)
        {
            if (_watcher is not null && path is not null && PathNames.Equals(path, _watched))
            {
                return;
            }

            LetGo();
            if (path is null || _stop is null || AppClock.UtcNow < _deafUntil)
            {
                return;
            }

            try
            {
                var watcher = NewWatcher(path);
                (_watcher, _watched) = (watcher, path); // before it listens: it may fail in that moment already
                watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
                watcher.Created += (_, _) => Wake();
                watcher.Changed += (_, _) => Wake();
                watcher.Renamed += (_, _) => Wake();
                watcher.Error += (_, _) => OnDeaf(watcher);
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException or ObjectDisposedException)
            {
                Log.Info($"The incoming folder tells nothing by itself: {exception.GetType().Name}"); // every minute somebody looks
                LetGo();
            }
        }
    }

    /// <summary>The share is gone, or too much happened at once. The next pass sees everything; whoever listened anew at once could fail for ever, so for a while only the clock leads there.</summary>
    private static void OnDeaf(FileSystemWatcher watcher)
    {
        lock (Gate)
        {
            if (_watcher != watcher)
            {
                return;
            }

            _deafUntil = AppClock.UtcNow + Interval;
            LetGo();
        }

        Wake();
    }

    private static void LetGo()
    {
        _watcher?.Dispose();
        (_watcher, _watched) = (null, null);
    }

    private static void Wake()
    {
        lock (Gate)
        {
            _wake.TrySetResult();
        }
    }

    private static void OnSettings(object? sender, AppSettings settings) => Wake();

    /// <summary>The sync tells its state every few seconds: only another one matters here.</summary>
    private static void OnChanged(object? sender, EventArgs e)
    {
        var now = (StateNow(), PlaceNow());
        lock (Gate)
        {
            if (now == _told)
            {
                return;
            }

            _told = now;
        }

        Wake();
        StatusChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The company and its folder.</summary>
    private static (Guid?, Guid?, string?) PlaceNow() => (Session.ConnectionId, Session.Company?.Id, Folder?.Path);

    private static InboxState StateNow() => Session.Company is null || !IsOffered ? InboxState.None
        : !IsAllowed ? InboxState.NoRight
        : Folder is not { IsOn: true } ? InboxState.Off
        : !SyncService.CanWrite ? InboxState.Offline
        : InboxState.Watching;

    private static DateTimeOffset? LastRun() => Session.ConnectionId is { } connection && Session.Company?.Id is { } company ? InboxStore.LastRun(connection, company) : null;

    private static void Tell(InboxState state, IReadOnlyList<InboxFile>? left)
    {
        lock (Gate)
        {
            var place = PlaceNow();
            _status = new InboxStatus(state, null, left ?? (state is InboxState.Offline or InboxState.FolderMissing && place == _place ? _status.Left : null));
            _place = place;
        }

        StatusChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Nobody stands at the folder: what became of its files comes up at the edge of the screen.</summary>
    private static void Announce(InboxReport report)
    {
        if (report.IsEmpty)
        {
            return;
        }

        var target = report.Refused.Count > 0 ? null
            : report.Taken is [var only] ? new NoticeTarget(PurchasingDocuments.Invoice, only.Document)
            : new NoticeTarget(Href: "/purchasing/invoices");
        Notices.Show(new Notice(T("Eingangsordner", "Incoming folder"), report.Text, IsWarning: report.Refused.Count > 0, target));
    }

    // ---------------------------------------------------------------------------------------------------------------- one pass

    /// <summary>How a file looks from outside.</summary>
    private readonly record struct FileState(long Length, DateTime Written);

    private sealed class Pass
    {
        public List<(string Name, Guid Document)> Taken { get; } = [];

        public List<string> Known { get; } = [];

        public List<InboxFile> Refused { get; } = [];

        public List<InboxFile> Left { get; } = [];

        /// <summary>The files the server had a problem with.</summary>
        public int Faults { get; set; }

        /// <summary>There is no point in going on: the server is away, or takes nothing from this person.</summary>
        public bool IsOver { get; set; }

        /// <summary>Why: it holds for every file that was not asked about any more.</summary>
        public string WhyOver { get; set; } = "";

        /// <summary>The content of the file that is under way.</summary>
        public string? Hash { get; set; }

        public InboxReport Report => new(Taken, Known, Refused, Left);
    }

    /// <param name="access">The server.</param>
    /// <param name="company">The company the folder belongs to.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="isStill">The folder is still switched on, still this one, and its company still open. Asked before every file: the one that is on its way ends, and no other begins.</param>
    /// <param name="change">Ends the waiting when the setting changes.</param>
    /// <param name="ct">Ends everything.</param>
    private static async Task<InboxReport> PassAsync(ServerAccess access, Guid company, string folder, Func<bool> isStill, CancellationToken change, CancellationToken ct)
    {
        var pass = new Pass();
        var first = Look(folder);
        if (first.Count == 0)
        {
            return pass.Report;
        }

        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(change, ct))
        {
            await Pause.WaitAsync(Settling, wait.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        ct.ThrowIfCancellationRequested();
        if (!isStill())
        {
            return pass.Report;
        }

        foreach (var (path, state) in Look(folder).OrderBy(file => file.Key, PathNames))
        {
            ct.ThrowIfCancellationRequested();
            if (pass.IsOver || !isStill())
            {
                break;
            }

            if (!first.TryGetValue(path, out var before) || before != state)
            {
                pass.Left.Add(new InboxFile(Path.GetFileName(path), Writing));
                continue;
            }

            await TakeQuietlyAsync(access, company, new FileInfo(path), folder, pass, isStill, ct).ConfigureAwait(false);
        }

        return pass.Report;
    }

    private static string Writing => T("Die Datei wird noch geschrieben.", "The file is still being written.");

    /// <summary>One file nobody expected anything of must not hold up the others: it stays, with a reason, and is tried less and less often.</summary>
    private static async Task TakeQuietlyAsync(ServerAccess access, Guid company, FileInfo file, string? folder, Pass pass, Func<bool> isStill, CancellationToken ct)
    {
        pass.Hash = null;
        try
        {
            await TakeAsync(access, company, file, folder, pass, isStill, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Error("A file of the incoming folder was not sent", exception);
            if (folder is not null && pass.Hash is { } hash)
            {
                PutOff(hash);
            }

            pass.Left.Add(new InboxFile(file.Name, T("Mit dieser Datei stimmt etwas nicht, sie bleibt liegen.", "Something is wrong with this file, it stays.")));
        }
    }

    /// <summary>
    /// The name a file goes out with. A quotation mark or a control character would end the field of the form it stands in; Windows allows no such name, a Mac and a share do. The file keeps its own.
    /// </summary>
    internal static string SafeName(string name) => string.Concat(name.Select(letter => char.IsControl(letter) || letter is '"' or '\\' or '/' ? '_' : letter));

    /// <summary>The PDF and XML files of a folder, without those of its folders.</summary>
    private static Dictionary<string, FileState> Look(string folder)
    {
        var found = new Dictionary<string, FileState>(PathNames);
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Temporary, IgnoreInaccessible = false }))
        {
            if (IsInvoice(file.Name))
            {
                found[file.FullName] = new FileState(file.Length, file.LastWriteTimeUtc);
            }
        }

        return found;
    }

    /// <summary>Only by its name; what is in it the server looks at. Programs begin the names of files they are not done with like this.</summary>
    private static bool IsInvoice(string path) =>
        Path.GetFileName(path) is { Length: > 0 } name && name[0] is not ('.' or '~') && Path.GetExtension(name).ToLowerInvariant() is ".pdf" or ".xml";

    /// <summary>Sends a file and puts it away. <paramref name="folder"/> null: somebody dropped it. It stays where it is, and they learn at once what became of it, for nobody tries it again.</summary>
    private static async Task TakeAsync(ServerAccess access, Guid company, FileInfo file, string? folder, Pass pass, Func<bool> isStill, CancellationToken ct)
    {
        void Leave(string reason) => pass.Left.Add(new InboxFile(file.Name, reason));

        byte[] content;
        FileState state;
        try
        {
            file.Refresh();
            state = new FileState(file.Length, file.LastWriteTimeUtc);
            if (state.Length > LargestFile)
            {
                Leave(F("Die Datei ist größer als {0} MB.", "The file is larger than {0} MB.", LargestFile / 1024 / 1024)); // never read, never sent, and nobody but its owner touches it
                return;
            }

            // refused while another program writes it
            await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            content = new byte[state.Length];
            await stream.ReadExactlyAsync(content, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Leave(exception is FileNotFoundException or DirectoryNotFoundException ? T("Die Datei ist weg.", "The file is gone.")
                : folder is null ? T("Die Datei ist noch in Benutzung, schließ sie und zieh sie noch einmal her.", "The file is still in use, close it and drop it again.") : Writing);
            return;
        }

        if (!HasEnd(file.FullName, content))
        {
            if (folder is null)
            {
                await Pause.WaitAsync(Settling, ct).ConfigureAwait(false); // some programs write files without an end: as it is the same a moment later, it is one
                file.Refresh();
                if (!file.Exists || new FileState(file.Length, file.LastWriteTimeUtc) != state)
                {
                    Leave(T("Die Datei wird noch geschrieben, zieh sie gleich noch einmal her.", "The file is still being written, drop it again in a moment."));
                    return;
                }
            }
            else if (!IsOldEnough(file.FullName, state))
            {
                Leave(T("Die Datei ist noch nicht vollständig.", "The file is not complete yet."));
                return;
            }
        }
        else
        {
            lock (Gate)
            {
                Unfinished.Remove(file.FullName);
            }
        }

        var hash = pass.Hash = Convert.ToHexStringLower(SHA256.HashData(content));
        var entry = InboxStore.Find(access.ConnectionId, company, hash) ?? new InboxEntry(hash, InboxStep.None, file.Name, 0);
        if (entry.Step is InboxStep.None or InboxStep.Sent)
        {
            if (folder is not null && IsWaiting(hash))
            {
                Leave(T("Der Server hatte ein Problem damit, der nächste Versuch kommt später.", "The server had a problem with it, the next try comes later."));
                return;
            }

            if (!isStill())
            {
                return; // the setting changed while the file was read
            }

            entry = await SendAsync(access, company, entry, content, file.Name, pass, Leave, folder is not null, ct).ConfigureAwait(false);
            if (entry.Step is not (InboxStep.Taken or InboxStep.Refused))
            {
                return;
            }
        }
        else if (folder is null)
        {
            // the server answered already and the file could not be put away. Its answer may be another one by now, so it is asked again; a clear one stays, and in the folder the file only has to be put away
            await SendAsync(access, company, entry with { Step = InboxStep.None, Round = entry.Round + 1, Reason = null }, content, file.Name, pass, Leave, isTriedAgain: false, ct).ConfigureAwait(false);
            return;
        }

        if (folder is null || await PutAwayAsync(file, state, folder, entry, Leave).ConfigureAwait(false))
        {
            InboxStore.Save(access.ConnectionId, company, entry with { Step = InboxStep.None, Round = entry.Round + 1, Reason = null });
        }
    }

    /// <summary>
    /// Sends a file under its key. The answer is written down before anything else happens. No answer, or one that says nothing about the file: it stays, and goes up once more under the same key.
    /// </summary>
    private static async Task<InboxEntry> SendAsync(ServerAccess access, Guid company, InboxEntry entry, byte[] content, string name, Pass pass, Action<string> leave, bool isTriedAgain, CancellationToken ct)
    {
        InboxEntry Write(InboxEntry next)
        {
            InboxStore.Save(access.ConnectionId, company, next);
            return next;
        }

        entry = Write(entry.Step == InboxStep.Sent ? entry : entry with { Step = InboxStep.Sent, Name = name });
        try
        {
            using var body = new MultipartFormDataContent("matbiz-" + entry.Hash[..32]); // the same words each time: the key belongs to them
            var part = new ByteArrayContent(content);
            part.Headers.ContentType = new(Path.GetExtension(entry.Name).Equals(".xml", StringComparison.OrdinalIgnoreCase) ? "application/xml" : "application/pdf");
            body.Add(part, "file", SafeName(entry.Name));
            var made = await access.Uploads.PostAsync(Import, body, DocumentJson.Default.InvoiceImportDto, entry.Key, ct).ConfigureAwait(false);
            if (made.Document is not { } document || document.Id == Guid.Empty)
            {
                throw new System.Text.Json.JsonException("The answer names no document.");
            }

            entry = Write(entry with { Step = InboxStep.Taken });
            Forget(entry.Hash);
            if (made.AlreadyThere)
            {
                pass.Known.Add(name);
            }
            else
            {
                pass.Taken.Add((name, document.Id));
            }

            return entry;
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception) && !ct.IsCancellationRequested)
        {
            Log.Info($"A file of the incoming folder was not taken: {ApiErrors.Kind(exception)}");
            if (IsNo(exception))
            {
                var reason = ApiErrors.ToBusiness(exception, isOpen: false).Message;
                pass.Refused.Add(new InboxFile(name, reason));
                Forget(entry.Hash);
                return Write(entry with { Step = InboxStep.Refused, Reason = reason });
            }

            if (exception is MatBizApiException { Status: >= 400 and < 500 and not (401 or 429) } && ApiErrors.OutcomeOf(exception) is ChangeOutcome.Refused or ChangeOutcome.NotDone)
            {
                entry = Write(entry with { Step = InboxStep.None, Round = entry.Round + 1 }); // the server gives this no again under the same key for a day, also when the right is there by then
            }

            var isAway = exception is HttpRequestException && ApiErrors.OutcomeOf(exception) == ChangeOutcome.NotDone;
            pass.IsOver = isAway || exception is MatBizApiException { Status: 401 or 403 or 404 or 429 } or MatBizApiException { Code: ApiCodes.ModuleOff } || ++pass.Faults >= MostFaults;
            if (!isAway && isTriedAgain)
            {
                PutOff(entry.Hash);
            }

            leave(pass.WhyOver = ApiErrors.ToBusiness(exception, isOpen: false).Message);
            return entry;
        }
    }

    /// <summary>MatBiz looked at the file and does not want it. Everything else (a right, a proxy, too many calls, a fault) says nothing about the file.</summary>
    private static bool IsNo(Exception exception) => exception is MatBizApiException { Status: 400 or 413 or 415 or 422 } api
        && ApiErrors.OutcomeOf(api) == ChangeOutcome.Refused && api.Code is not (ApiCodes.IdempotencyMismatch or "no_company" or "no_person");

    /// <summary>A file without an end is as it was for so long that nobody writes it any more.</summary>
    private static bool IsOldEnough(string path, FileState state)
    {
        lock (Gate)
        {
            if (!Unfinished.TryGetValue(path, out var known) || known.File != state)
            {
                Unfinished[path] = (state, AppClock.UtcNow);
                return false;
            }

            return AppClock.UtcNow - known.Since >= Patience;
        }
    }

    /// <summary>A PDF and an XML file have an end. One that was cut off, or that a network still fills, has none.</summary>
    private static bool HasEnd(string path, byte[] content)
    {
        var tail = content.AsSpan(Math.Max(0, content.Length - 2048));
        return Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? tail.IndexOf("%%EOF"u8) >= 0 : EndsWithTag(tail);

        static bool EndsWithTag(ReadOnlySpan<byte> tail)
        {
            var end = tail.Length - 1;
            while (end >= 0 && tail[end] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t' or 0 && !(tail[end] == 0 && (end == 0 || tail[end - 1] == 0)))
            {
                end--; // a single zero belongs to the last letter of UTF-16, a row of them is a file that is still filled
            }

            return end >= 0 && tail[end] == (byte)'>';
        }
    }

    /// <summary>Moves a file that is through. False: it did not work, and the next pass only does this once more.</summary>
    private static async Task<bool> PutAwayAsync(FileInfo file, FileState state, string folder, InboxEntry entry, Action<string> leave)
    {
        try
        {
            file.Refresh();
            if (!file.Exists || new FileState(file.Length, file.LastWriteTimeUtc) != state)
            {
                return true; // somebody else moved it, or wrote another file in its place: that one is looked at by itself
            }

            var target = entry.Step == InboxStep.Taken ? Path.Combine(folder, DoneFolder, AppClock.Now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)) : Path.Combine(folder, ErrorFolder);
            Directory.CreateDirectory(target);
            var moved = MoveInto(target, file);
            if (entry.Step == InboxStep.Refused)
            {
                await NoteAsync(target, moved, entry.Reason ?? "").ConfigureAwait(false);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Info($"A file of the incoming folder was not moved: {exception.GetType().Name}");
            file.Refresh();
            if (!file.Exists)
            {
                return true;
            }

            leave(entry is { Step: InboxStep.Refused, Reason: { Length: > 0 } reason } ? F("Abgelehnt, und die Datei ließ sich nicht verschieben: {0}", "Refused, and the file could not be moved: {0}", reason)
                : T("Die Datei ließ sich nicht verschieben.", "The file could not be moved."));
            return false;
        }
    }

    /// <summary>Why the server did not want it, beside the file. That is there already, so a full disk changes nothing about it.</summary>
    private static async Task NoteAsync(string folder, string moved, string reason)
    {
        try
        {
            await using var note = new FileStream(FreeName(folder, Path.GetFileName(moved) + ".txt"), FileMode.CreateNew, FileAccess.Write);
            await note.WriteAsync(System.Text.Encoding.UTF8.GetBytes(reason + Environment.NewLine)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Info($"The reason was not written beside a refused file: {exception.GetType().Name}");
        }
    }

    /// <summary>Never onto another file: one with the same name gets a number.</summary>
    private static string MoveInto(string folder, FileInfo file)
    {
        for (var round = 0; ; round++)
        {
            var target = FreeName(folder, file.Name);
            try
            {
                File.Move(file.FullName, target, overwrite: false);
                return target;
            }
            catch (IOException) when (round < 5 && File.Exists(target) && File.Exists(file.FullName))
            {
                // another computer took the name in this moment
            }
        }
    }

    private static string FreeName(string folder, string name)
    {
        var target = Path.Combine(folder, name);
        for (var number = 2; File.Exists(target) || Directory.Exists(target); number++)
        {
            target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({number}){Path.GetExtension(name)}");
        }

        return target;
    }

    // ---------------------------------------------------------------------------------------------------------------- files the server fails at

    private static bool IsWaiting(string hash)
    {
        lock (Gate)
        {
            return Failing.TryGetValue(hash, out var known) && AppClock.UtcNow < known.NotBefore;
        }
    }

    /// <summary>1, 2, 4 … minutes, at most an hour: a file the server cannot digest is not sent every minute for ever.</summary>
    private static void PutOff(string hash)
    {
        lock (Gate)
        {
            var times = Failing.TryGetValue(hash, out var known) ? known.Times + 1 : 1;
            Failing[hash] = (times, AppClock.UtcNow.AddMinutes(Math.Min(60, Math.Pow(2, times - 1))));
        }
    }

    private static void Forget(string hash)
    {
        lock (Gate)
        {
            Failing.Remove(hash);
        }
    }
}
