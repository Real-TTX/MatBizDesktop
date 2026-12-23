using System.Net;
using System.Net.Sockets;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>The address of a MatBiz server as a person types or pastes it. It is always https; http only inside the person's own network, because the key of this computer goes with every call.</summary>
public static class ServerAddress
{
    /// <summary>
    /// The address the program works with (<c>https://biz.example.com</c>): https when no scheme was typed, without a user name, a path, a query or a slash at the end. Throws a
    /// <see cref="BusinessException"/> at the field <see cref="ConnectionService.AddressField"/> when it is none.
    /// </summary>
    public static string Parse(string? typed)
    {
        var text = typed?.Trim() ?? "";
        if (text.Length == 0)
        {
            throw new BusinessException(T("Gib die Adresse deines Servers ein.", "Enter the address of your server."), ConnectionService.AddressField);
        }

        if (!Uri.TryCreate(text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text, UriKind.Absolute, out var uri) || uri.Host.Length == 0
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new BusinessException(T("Das ist keine Adresse eines Servers.", "That is not the address of a server."), ConnectionService.AddressField);
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !IsOwnNetwork(uri))
        {
            throw new BusinessException(T("Diese Adresse braucht https.", "This address needs https."), ConnectionService.AddressField);
        }

        return $"{uri.Scheme}://{uri.Host}{(uri.IsDefaultPort ? "" : $":{uri.Port}")}";
    }

    /// <summary>This computer and private networks: localhost, *.local, a name without a dot, the private and link-local ranges of IPv4 and IPv6.</summary>
    internal static bool IsOwnNetwork(Uri uri)
    {
        if (!IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address))
        {
            var name = uri.Host;
            return !name.Contains('.', StringComparison.Ordinal)
                || name.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal; // fe80::/10, fc00::/7
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168)
            || (bytes[0] == 169 && bytes[1] == 254);
    }
}
