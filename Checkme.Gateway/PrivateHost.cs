using System.Net;

namespace Checkme.Gateway;

/// <summary>
/// Tells by its name alone, without asking DNS, whether a host can be reached from a private network at most: what is not
/// known to be private counts as public.
/// </summary>
internal static class PrivateHost
{
    /// <summary>Loopback, private, shared (carriers and VPNs such as Tailscale) and link-local addresses.</summary>
    private static readonly IPNetwork[] Networks =
    [
        .. new[] { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "100.64.0.0/10", "169.254.0.0/16", "::1/128", "fc00::/7", "fe80::/10" }
            .Select(IPNetwork.Parse),
    ];

    /// <summary>Names that no public DNS server ever answers for (RFC 6761, 6762, 8375 and ICANN's <c>.internal</c>).</summary>
    private static readonly string[] Endings = [".localhost", ".local", ".internal", ".home.arpa", ".test"];

    public static bool IsPrivate(string host) => Read(host) switch
    {
        (_, { } address) => Networks.Any(network => network.Contains(address)),
        // A name without a dot is one of the local network.
        ({ } name, _) => !name.Contains('.') || Endings.Any(ending => name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)),
    };

    public static bool IsLoopback(string host) => Read(host) switch
    {
        (_, { } address) => IPAddress.IsLoopback(address),
        ({ } name, _) => name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase),
    };

    private static (string Name, IPAddress? Address) Read(string host) =>
        IPAddress.TryParse(host.Trim('[', ']'), out var address)
            ? (host, address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
            : (host.TrimEnd('.'), null);
}
