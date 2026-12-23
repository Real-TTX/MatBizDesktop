namespace MatBiz.Core.Models;

/// <summary>How the cache of the open company stands to its server.</summary>
public enum SyncState
{
    /// <summary>No company is open.</summary>
    None = 0,

    /// <summary>The server is asked for the first time, or more of its answer is still to come.</summary>
    Syncing = 1,

    /// <summary>Everything the server had is here; it is asked again every few seconds.</summary>
    Online = 2,

    /// <summary>The server cannot be reached, has a problem or asks for patience. The cache stays readable, MatBiz tries again by itself.</summary>
    Offline = 3,

    /// <summary>The server does not take the key of this computer any more: signing in again is the way (<see cref="ConnectionState.Lost"/>).</summary>
    Lost = 4,
}

/// <summary>What the pages show and ask about the sync (<see cref="Business.SyncService.Status"/>).</summary>
/// <param name="State">The state.</param>
/// <param name="Host">The server, without the scheme; null without a connection.</param>
/// <param name="LastSync">When everything the server had was here the last time, also before this start of the program; null: never, or not since the cache is filled again.</param>
/// <param name="CanWrite">The server has answered and can be written to.</param>
public sealed record SyncStatus(SyncState State, string? Host = null, DateTimeOffset? LastSync = null, bool CanWrite = false)
{
    /// <summary>The cache is being filled: a part of the records is not here yet. While the server is away the lists look complete and are not.</summary>
    public bool IsFilling { get; init; }

    /// <summary>It is not the server that fails but the cache on this computer.</summary>
    public bool IsCacheBroken { get; init; }

    /// <summary>"Cache neu aufbauen" has a point now.</summary>
    public bool CanRebuild => CanWrite || IsCacheBroken;
}
