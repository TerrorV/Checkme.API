using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.API.Tests;

/// <summary>
/// CM-051: behind the local stack's gateway the rate limit still counts per client. X-Forwarded-For is
/// honoured only when <c>ForwardedHeaders:Enabled</c> is set and the peer is loopback.
/// </summary>
public sealed class ForwardedHeadersTests(CheckmeApiFactory factory) : IClassFixture<CheckmeApiFactory>
{
    /// <summary>Test-only header that sets the TCP peer address, which the in-memory server leaves empty.</summary>
    private const string PeerHeader = "X-Test-Peer";

    private WebApplicationFactory<Program> Host(bool forwardedHeaders) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:PermitLimit", "1");
            builder.UseSetting("RateLimiting:Window", "01:00:00");
            builder.UseSetting("ForwardedHeaders:Enabled", forwardedHeaders ? "true" : "false");
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, PeerAddressFilter>());
        });

    [Fact]
    public async Task Enabled_from_loopback_each_forwarded_client_has_its_own_limit()
    {
        using var host = Host(forwardedHeaders: true);
        using var client = host.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, await Get(client, peer: "127.0.0.1", forwardedFor: "198.51.100.1"));
        Assert.Equal(HttpStatusCode.NotFound, await Get(client, peer: "127.0.0.1", forwardedFor: "198.51.100.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(client, peer: "127.0.0.1", forwardedFor: "198.51.100.1"));
    }

    [Fact]
    public async Task All_addresses_of_one_IPv6_connection_are_one_client()
    {
        using var host = Host(forwardedHeaders: true);
        using var client = host.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, await Get(client, peer: "127.0.0.1", forwardedFor: "2001:db8:1:2::1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(client, peer: "127.0.0.1", forwardedFor: "2001:db8:1:2:ffff::9"));
        Assert.Equal(HttpStatusCode.NotFound, await Get(client, peer: "127.0.0.1", forwardedFor: "2001:db8:1:3::1"));
    }

    [Fact]
    public async Task Enabled_but_from_a_remote_peer_the_header_is_ignored()
    {
        using var host = Host(forwardedHeaders: true);
        using var client = host.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, await Get(client, peer: "203.0.113.9", forwardedFor: "198.51.100.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(client, peer: "203.0.113.9", forwardedFor: "198.51.100.2"));
    }

    [Fact]
    public async Task Disabled_by_default_the_header_is_ignored_even_from_loopback()
    {
        using var host = Host(forwardedHeaders: false);
        using var client = host.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, await Get(client, peer: "127.0.0.1", forwardedFor: "198.51.100.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(client, peer: "127.0.0.1", forwardedFor: "198.51.100.2"));
    }

    private static async Task<HttpStatusCode> Get(HttpClient client, string peer, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v2/lists/{Guid.NewGuid()}");
        request.Headers.Add(PeerHeader, peer);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private sealed class PeerAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[PeerHeader], out var peer))
                {
                    context.Connection.RemoteIpAddress = peer;
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
