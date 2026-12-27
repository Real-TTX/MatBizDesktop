namespace MatBiz.Core.Models;

/// <summary>Where the sign-in of this computer at MatCloud stands. No network is no state: the sign-in still holds then.</summary>
public enum CloudState
{
    /// <summary>Not signed in.</summary>
    None = 0,

    Connected = 1,

    /// <summary>MatCloud does not know this computer any more: it was removed there.</summary>
    Lost = 2,

    /// <summary>MatCloud knows this computer and answers that MatBiz is switched off there (<see cref="CloudAccount.Notice"/>).</summary>
    SwitchedOff = 3,
}

/// <summary>
/// The account of MatCloud this computer is signed in with, as settings.json keeps it. It leads to the list of the person's servers (<see cref="Business.ServerDirectory"/>) and to nothing else:
/// the records stay at the MatBiz server. Only <see cref="Business.CloudService"/> writes it.
/// </summary>
public sealed record CloudAccount
{
    /// <summary>The address, as <see cref="Business.ServerAddress"/> makes it: <c>https://matcloud.info</c>.</summary>
    public required string ServerUrl { get; init; }

    public required string UserName { get; init; }

    public string DisplayName { get; init; } = "";

    public CloudState State { get; init; } = CloudState.Connected;

    /// <summary>Why MatBiz is switched off, in the words of MatCloud.</summary>
    public string Notice { get; init; } = "";

    /// <summary>When MatCloud last answered.</summary>
    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>The sign-in the key belongs to: a new one with every sign-in.</summary>
    public required Guid KeyId { get; init; }

    /// <summary>What <see cref="Infrastructure.CloudKeys"/> needs to read the key: protected for this person on Windows, empty on macOS. Never the key.</summary>
    public string ProtectedKey { get; init; } = "";

    /// <summary>The address without the scheme.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Host => Uri.TryCreate(ServerUrl, UriKind.Absolute, out var uri) ? uri.Authority : ServerUrl;

    /// <summary>What a log may hold.</summary>
    public override string ToString() => $"CloudAccount {{ State = {State} }}";
}
