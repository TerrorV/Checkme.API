using Yarp.ReverseProxy;

namespace Checkme.Gateway.Accounts;

/// <summary>Where the reverse proxy finds a service, for the gateway's own calls, so that each address is configured once.</summary>
internal static class ServiceAddress
{
    /// <summary>Checkme.API's cluster in the <c>ReverseProxy</c> section.</summary>
    public const string Checkme = "checkme";

    /// <summary>InventoryService's cluster.</summary>
    public const string Inventory = "inventory";

    /// <summary>Without a slash at the end.</summary>
    public static string Of(IProxyStateLookup proxy, string cluster) =>
        proxy.TryGetCluster(cluster, out var found) && found.Destinations.Values.FirstOrDefault() is { } destination
            ? destination.Model.Config.Address.TrimEnd('/')
            : throw new InvalidOperationException($"ReverseProxy:Clusters:{cluster} has no destination.");

    /// <summary>
    /// For the gateway's own calls. No redirects: the key goes to InventoryService only. Not from IHttpClientFactory, whose
    /// log at Trace has the headers.
    /// </summary>
    public static HttpClient CreateClient(TimeSpan timeout) =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false }) { Timeout = timeout };
}
