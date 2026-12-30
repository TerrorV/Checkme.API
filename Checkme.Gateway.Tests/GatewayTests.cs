using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Checkme.Gateway.Tests;

/// <summary>
/// CM-051: the gateway serves the built client and forwards the two APIs on one origin. The upstreams are
/// small real HTTP servers on loopback, because the reverse proxy talks to them over sockets.
/// </summary>
public sealed class GatewayTests : IAsyncLifetime
{
    /// <summary>The browser's address as the gateway sees it (the in-memory server leaves it empty).</summary>
    private const string BrowserAddress = "198.51.100.7";
    private const string IndexHtml = "<!doctype html><title>Checkme</title>";
    private readonly string _clientRoot = Path.Combine(Path.GetTempPath(), $"checkme-gateway-{Guid.NewGuid():N}");
    private WebApplication? _checkme;
    private WebApplication? _inventory;
    private WebApplicationFactory<Program>? _gateway;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(_clientRoot, "assets"));
        await File.WriteAllTextAsync(Path.Combine(_clientRoot, "index.html"), IndexHtml);
        await File.WriteAllTextAsync(Path.Combine(_clientRoot, "assets", "index-abc123.js"), "console.log(1);");
        await File.WriteAllTextAsync(Path.Combine(_clientRoot, "sw.js"), "self.skipWaiting();");
        await File.WriteAllTextAsync(Path.Combine(_clientRoot, "manifest.webmanifest"), "{}");

        _checkme = await StartUpstream("checkme");
        _inventory = await StartUpstream("inventory");

        _gateway = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Gateway:ClientRoot", _clientRoot);
            builder.UseSetting("ReverseProxy:Clusters:checkme:Destinations:local:Address", Address(_checkme));
            builder.UseSetting("ReverseProxy:Clusters:inventory:Destinations:local:Address", Address(_inventory));
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, BrowserAddressFilter>());
        });
    }

    public async Task DisposeAsync()
    {
        _gateway?.Dispose();
        foreach (var upstream in new[] { _checkme, _inventory })
        {
            if (upstream is not null)
            {
                await upstream.DisposeAsync();
            }
        }

        Directory.Delete(_clientRoot, recursive: true);
    }

    [Fact]
    public async Task Root_serves_the_client_shell_without_long_caching()
    {
        using var response = await Client().GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(IndexHtml, await response.Content.ReadAsStringAsync());
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Fingerprinted_assets_are_cached_and_the_service_worker_is_revalidated()
    {
        var client = Client();

        using var asset = await client.GetAsync("/assets/index-abc123.js");
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Equal("public, max-age=31536000, immutable", asset.Headers.CacheControl?.ToString());

        using var worker = await client.GetAsync("/sw.js");
        Assert.Equal(HttpStatusCode.OK, worker.StatusCode);
        Assert.Equal("no-cache", worker.Headers.CacheControl?.ToString());

        using var manifest = await client.GetAsync("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Unknown_client_path_gets_the_app_shell()
    {
        using var response = await Client().GetAsync("/l/some-deep-link");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(IndexHtml, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_second_app_is_served_like_the_first()
    {
        const string page = "<!doctype html><title>Checkme for businesses</title>";
        Directory.CreateDirectory(Path.Combine(_clientRoot, "business", "assets"));
        await File.WriteAllTextAsync(Path.Combine(_clientRoot, "business", "index.html"), page);
        await File.WriteAllTextAsync(Path.Combine(_clientRoot, "business", "assets", "index-def456.js"), "console.log(2);");
        await File.WriteAllTextAsync(Path.Combine(_clientRoot, "business", "sw.js"), "self.skipWaiting();");
        await File.WriteAllTextAsync(Path.Combine(_clientRoot, "business", "manifest.webmanifest"), "{}");
        var client = _gateway!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Each answer beside that of the first app for the same thing: the headers are the same but for length and time.
        foreach (var (path, first, body) in new[]
                 {
                     ("/business/", "/", page),
                     ("/business/index.html", "/index.html", page),
                     ("/business/make/batch?x=1", "/some/deep-link", page),
                     ("/business/assets/index-def456.js", "/assets/index-abc123.js", "console.log(2);"),
                     ("/business/sw.js", "/sw.js", "self.skipWaiting();"),
                     ("/business/manifest.webmanifest", "/manifest.webmanifest", "{}"),
                 })
        {
            using var response = await client.GetAsync(path);
            using var other = await client.GetAsync(first);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(body, await response.Content.ReadAsStringAsync());
            Assert.Equal(Headers(other), Headers(response));
        }

        using var asset = await client.GetAsync("/business/assets/index-def456.js");
        Assert.Equal("public, max-age=31536000, immutable", asset.Headers.CacheControl?.ToString());
        using var worker = await client.GetAsync("/business/sw.js");
        Assert.Equal("no-cache", worker.Headers.CacheControl?.ToString());

        using var withoutSlash = await client.GetAsync("/business");
        Assert.Equal(HttpStatusCode.MovedPermanently, withoutSlash.StatusCode);
        Assert.Equal("/business/", withoutSlash.Headers.Location?.AbsolutePath);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/business/", new StringContent("{}"))).StatusCode);

        // The first app keeps its own addresses, also one that begins alike.
        foreach (var path in new[] { "/", "/l/some-deep-link", "/businesses", "/x/business/" })
        {
            Assert.Equal(IndexHtml, await client.GetStringAsync(path));
        }

        static IEnumerable<string> Headers(HttpResponseMessage response) => response.Headers.Concat(response.Content.Headers)
            .Where(header => header.Key is not ("Content-Length" or "Last-Modified" or "ETag" or "Date"))
            .Select(header => $"{header.Key}: {string.Join(", ", header.Value)}").Order();
    }

    [Theory]
    [InlineData("/business")]
    [InlineData("/business/")]
    [InlineData("/business/make")]
    public async Task A_client_with_one_app_has_nothing_else_at_the_address_of_the_second(string path) =>
        Assert.Equal(IndexHtml, await Client().GetStringAsync(path));

    [Theory]
    [InlineData("/api/v1/Lists")]
    [InlineData("/api/Items")]
    [InlineData("/gateway/nothing")]
    public async Task Reserved_path_without_a_route_is_404_not_the_shell(string path)
    {
        using var response = await Client().GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Post_to_a_client_path_is_404()
    {
        using var response = await Client().PostAsync("/somewhere", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/v2/lists", "/api/v2/lists")]
    [InlineData("/api/v2/lists/abc/changes?since=3", "/api/v2/lists/abc/changes?since=3")]
    [InlineData("/health", "/health")]
    [InlineData("/openapi/v2.json", "/openapi/v2.json")]
    public async Task Checkme_paths_reach_Checkme_API_unchanged(string path, string expected)
    {
        var echo = await Echo(path);

        Assert.Equal("checkme", echo.Upstream);
        Assert.Equal(expected, echo.PathAndQuery);
        // Checkme.API rate-limits per client IP (ForwardedHeaders:Enabled in the stack).
        Assert.Equal(BrowserAddress, echo.ForwardedFor);
    }

    [Fact]
    public async Task Inventory_prefix_is_removed_before_forwarding()
    {
        var echo = await Echo("/inventory/api/Items?name=milk");

        Assert.Equal("inventory", echo.Upstream);
        Assert.Equal("/api/Items?name=milk", echo.PathAndQuery);
    }

    [Fact]
    public async Task Event_stream_is_forwarded_without_buffering()
    {
        // The upstream sends one event and then holds the stream open until the client goes away: the
        // event must arrive while the response is still open.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v2/lists/abc/events");
        using var response = await Client().SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var line = await reader.ReadLineAsync(timeout.Token);

        Assert.Equal("data: {\"version\":1}", line);
    }

    [Fact]
    public async Task Gateway_health_answers_without_upstreams()
    {
        using var response = await Client().GetAsync("/gateway/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public void Startup_fails_when_the_client_folder_has_no_index_html()
    {
        var empty = Directory.CreateTempSubdirectory("checkme-gateway-empty-");
        try
        {
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.UseSetting("Gateway:ClientRoot", empty.FullName));

            var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.Contains("index.html", error.Message);
        }
        finally
        {
            empty.Delete(recursive: true);
        }
    }

    private HttpClient Client() => _gateway!.CreateClient();

    private async Task<EchoResponse> Echo(string path)
    {
        using var response = await Client().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonSerializer.Deserialize<EchoResponse>(await response.Content.ReadAsStringAsync(), JsonSerializerOptions.Web)!;
    }

    private static string Address(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    /// <summary>A loopback server that echoes the request it got; <c>.../events</c> is an open event stream.</summary>
    private static async Task<WebApplication> StartUpstream(string name)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.Run(async context =>
        {
            if (context.Request.Path.Value!.EndsWith("/events", StringComparison.Ordinal))
            {
                context.Response.ContentType = "text/event-stream";
                await context.Response.WriteAsync("data: {\"version\":1}\n\n", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
                try
                {
                    await Task.Delay(Timeout.Infinite, context.RequestAborted);
                }
                catch (OperationCanceledException)
                {
                }

                return;
            }

            await context.Response.WriteAsJsonAsync(new EchoResponse(
                name,
                context.Request.Path + context.Request.QueryString,
                context.Request.Headers["X-Forwarded-For"].ToString()));
        });
        await app.StartAsync();
        return app;
    }

    private sealed class BrowserAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(BrowserAddress);
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private sealed record EchoResponse(string Upstream, string PathAndQuery, string ForwardedFor);
}
