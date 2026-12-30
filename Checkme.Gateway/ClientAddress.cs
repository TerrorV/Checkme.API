using System.Net.Sockets;

namespace Checkme.Gateway;

/// <summary>Who counts as one client where calls are counted per address.</summary>
internal static class ClientAddress
{
    /// <summary>
    /// The IPv4 address, or the first half of the IPv6 one: a connection is given all addresses with the same first
    /// half, so counting each by itself would count nothing.
    /// </summary>
    public static string Of(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is { IsIPv4MappedToIPv6: true })
        {
            address = address.MapToIPv4();
        }

        return address is null ? "unknown"
            : address.AddressFamily == AddressFamily.InterNetworkV6 ? Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8)) + "/64"
            : address.ToString();
    }
}
