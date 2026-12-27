using MatBiz.Contracts.Client;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// One way to a server: the address, one key and one company, which never change. Another company or a new key is another access, so an answer that comes late is known by the access that asked
/// (<see cref="Business.Session"/>). No record: its text never shows the key.
/// </summary>
internal sealed class ServerAccess
{
    private readonly HttpClient _http;
    private readonly Uri _server;
    private readonly string _key;

    public ServerAccess(Guid connectionId, Guid keyId, string server, string key, Guid? company, HttpClient? http = null)
    {
        (ConnectionId, KeyId, _server, _key, Company, _http) = (connectionId, keyId, new Uri(server), key, company, http ?? ServerHttp.Client);
        Client = new MatBizClient(_http, _server, key, company);
    }

    public Guid ConnectionId { get; }

    public Guid KeyId { get; }

    public Guid? Company { get; }

    /// <summary>The server without the scheme (<c>biz.example.com</c>).</summary>
    public string Host => _server.Authority;

    public MatBizClient Client { get; }

    /// <summary>The same way for sending files, which may take minutes.</summary>
    public MatBizClient Uploads => new(ServerHttp.ForUploads(_http), _server, _key, Company);

    /// <summary>The same key for a connection that is there already (null: this one).</summary>
    public ServerAccess For(Guid? connectionId) =>
        connectionId is { } id && id != ConnectionId ? new ServerAccess(id, KeyId, _server.AbsoluteUri, _key, Company, _http) : this;

    /// <summary>The same key in another company (null: the server names one).</summary>
    public ServerAccess In(Guid? company) => company == Company ? this : new ServerAccess(ConnectionId, KeyId, _server.AbsoluteUri, _key, company, _http);
}
