namespace MatBiz.Core.Models;

/// <summary>What a connection leads to. MatBiz Desktop is the client of a server; other kinds come with their own packages.</summary>
public enum ConnectionKind
{
    Server = 0,
}

public enum ConnectionState
{
    /// <summary>The server knows this computer (as of the last answer).</summary>
    Connected = 0,

    /// <summary>The server does not take the key any more: the device was removed there, or the account is switched off.</summary>
    Lost = 1,

    /// <summary>Signed out, and the server does not know the sign-in in the browser.</summary>
    Refused = 2,
}

/// <summary>
/// A MatBiz server this computer is signed in at. The key is not part of it (<see cref="Infrastructure.DeviceKeys"/>). Only <see cref="Business.ConnectionService"/> makes and changes connections;
/// exactly one of them is open.
/// </summary>
public sealed record Connection
{
    public required Guid Id { get; init; }

    public ConnectionKind Kind { get; init; } = ConnectionKind.Server;

    /// <summary>The address, as <see cref="Business.ServerAddress"/> makes it: <c>https://biz.example.com</c>, without a path.</summary>
    public required string ServerUrl { get; init; }

    /// <summary>The name the server gives itself.</summary>
    public string ServerName { get; init; } = "";

    /// <summary>The e-mail address of the account.</summary>
    public string AccountName { get; init; } = "";

    /// <summary>The account at the server: the same person with a new address is still the same account.</summary>
    public Guid? AccountId { get; init; }

    /// <summary>The company to work in; every call names it.</summary>
    public Guid? CompanyId { get; init; }

    /// <summary>Its name, for the time before the server answered.</summary>
    public string CompanyName { get; init; } = "";

    public ConnectionState State { get; init; }

    /// <summary>When the server last answered who is signed in.</summary>
    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>The connection the program works with.</summary>
    public bool IsOpen { get; init; }

    /// <summary>The sign-in the key belongs to: a new one with every sign-in.</summary>
    internal Guid KeyId { get; init; }

    /// <summary>The server without the scheme (<c>biz.example.com</c>, <c>localhost:2501</c>).</summary>
    public string Host => new Uri(ServerUrl).Authority;

    /// <summary>The page of the server that lists the devices of the account.</summary>
    public string DevicesUrl => ServerUrl + "/Account/Devices";
}
