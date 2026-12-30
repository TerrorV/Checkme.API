using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace Checkme.Gateway;

/// <summary>
/// <c>Gateway:TrustedProxies</c>: the addresses or networks of the proxies in front of the gateway, such as the one that
/// ends TLS. Only what they say of a client's address and scheme is believed. Without any, <c>X-Forwarded-For</c> and
/// <c>X-Forwarded-Proto</c> count for nothing: anyone could write them.
/// </summary>
public static class TrustedProxies
{
    public const string Key = "Gateway:TrustedProxies";

    /// <summary>Goes before everything that asks for the client's address or for the scheme.</summary>
    /// <exception cref="InvalidOperationException">An entry is no address and no network.</exception>
    public static void UseTrustedProxies(this WebApplication app)
    {
        var section = app.Configuration.GetSection(Key);
        var entries = (section.Value ?? "").Split(',')
            .Concat(section.GetChildren().Select(child => child.Value ?? ""))
            .Select(entry => entry.Trim())
            .Where(entry => entry.Length > 0)
            .ToList();
        if (entries.Count == 0)
        {
            return;
        }

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            // From the last entry back to the first one that is no proxy of ours.
            ForwardLimit = null,
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var entry in entries)
        {
            if (IPAddress.TryParse(entry, out var address))
            {
                options.KnownProxies.Add(address);
            }
            else if (System.Net.IPNetwork.TryParse(entry, out var network) && network.PrefixLength > 0)
            {
                options.KnownIPNetworks.Add(network);
            }
            else
            {
                throw new InvalidOperationException(
                    $"'{Key}': '{entry}' is neither an address nor a network such as 10.0.0.0/8 (and not every address there is).");
            }
        }

        app.UseForwardedHeaders(options);
    }
}
