namespace MatBiz.Core.Models;

/// <summary>A MatBiz server another computer of the same MatCloud account is connected to. This computer is not signed in there: the person does that, and gets a key of this computer's own.</summary>
/// <param name="Id">The connection of the other computer.</param>
/// <param name="ServerUrl">The address, as <see cref="Business.ServerAddress"/> makes it.</param>
/// <param name="ServerName">The name the server gives itself.</param>
/// <param name="CompanyId">The company the other computer works in.</param>
/// <param name="CompanyName">Its name.</param>
public sealed record OfferedServer(Guid Id, string ServerUrl, string ServerName, Guid? CompanyId, string CompanyName)
{
    /// <summary>The server without the scheme.</summary>
    public string Host => new Uri(ServerUrl).Authority;

    /// <summary>What a person knows it by: the company, else the name of the server.</summary>
    public string Title => CompanyName.Length > 0 ? CompanyName : ServerName.Length > 0 ? ServerName : Host;
}
