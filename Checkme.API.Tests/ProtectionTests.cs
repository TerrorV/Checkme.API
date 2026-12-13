using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Checkme.API.Tests;

/// <summary>
/// CM-014 protection (api-v2.md rule 10): rate limit per client IP, request body cap of 256 KB, 2,000 live
/// items per list, CORS only for configured origins.
/// </summary>
public sealed class ProtectionTests(CheckmeApiFactory factory) : IClassFixture<CheckmeApiFactory>
{
    private const string AllowedOrigin = "https://app.checkme.test";
    private const string ForeignOrigin = "https://evil.example";

    private WebApplicationFactory<Program> With(params (string Key, string Value)[] settings) =>
        factory.WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        });

    // ---- rate limit ----

    [Fact]
    public async Task Requests_over_the_configured_limit_get_429_problem_with_retry_after()
    {
        using var host = With(("RateLimiting:PermitLimit", "3"), ("RateLimiting:Window", "01:00:00"));
        using var client = host.CreateClient();
        var url = $"/api/v2/lists/{Guid.NewGuid()}";

        for (var i = 0; i < 3; i++)
        {
            using var allowed = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
        }

        using var response = await client.GetAsync(url);

        await AssertProblem(response, HttpStatusCode.TooManyRequests);
        var retryAfter = Assert.Single(response.Headers.GetValues("Retry-After"));
        Assert.True(int.Parse(retryAfter, System.Globalization.CultureInfo.InvariantCulture) > 0);

        // The health probe is not counted or limited.
        using var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    // ---- request body cap ----

    [Fact]
    public async Task Body_of_exactly_256_KB_is_accepted()
    {
        using var client = factory.CreateClient();

        using var response = await client.PostAsync("/api/v2/lists", PaddedBody(Protection.MaxRequestBodyBytes));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Body_over_256_KB_gets_413_problem_and_creates_nothing()
    {
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();

        using var response = await client.PostAsync("/api/v2/lists", PaddedBody(Protection.MaxRequestBodyBytes + 1, id));

        await AssertProblem(response, HttpStatusCode.RequestEntityTooLarge);
        using var get = await client.GetAsync($"/api/v2/lists/{id}");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
    }

    [Fact]
    public async Task Chunked_body_over_256_KB_is_refused_by_the_server()
    {
        // A body without Content-Length can only be cut off while it is read: needs a real Kestrel server.
        using var host = new CheckmeApiFactory();
        host.UseKestrel(0);
        using var client = host.CreateClient();
        var id = Guid.NewGuid();
        var bytes = await PaddedBody(Protection.MaxRequestBodyBytes + 1, id).ReadAsByteArrayAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v2/lists") { Content = new UnsizedContent(bytes) };
        request.Headers.TransferEncodingChunked = true;

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        using var get = await client.GetAsync($"/api/v2/lists/{id}");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
    }

    // ---- item limit ----

    [Fact]
    public async Task The_2001st_item_is_rejected_with_list_full()
    {
        using var client = factory.CreateClient();
        using var created = await client.PostAsync("/api/v2/lists", content: null);
        var listId = (await ReadJson(created)).GetProperty("id").GetGuid();
        var opsUrl = $"/api/v2/lists/{listId}/ops";

        for (var batch = 0; batch < 20; batch++)
        {
            var ops = Enumerable.Range(0, 100).Select(i => AddJson($"Item {batch * 100 + i}")).ToArray();
            using var filled = await PostJson(client, opsUrl, Batch(ops));
            Assert.Equal(HttpStatusCode.OK, filled.StatusCode);
        }

        var itemId = Guid.NewGuid();
        using var response = await PostJson(client, opsUrl, Batch(AddJson("Item 2001", itemId)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJson(response);
        Assert.Equal(2000, body.GetProperty("version").GetInt32());
        var result = Assert.Single(body.GetProperty("results").EnumerateArray().ToList());
        Assert.Equal("rejected", result.GetProperty("status").GetString());
        Assert.Equal("list_full", result.GetProperty("reason").GetString());
        Assert.Equal(itemId, result.GetProperty("itemId").GetGuid());

        using var list = await client.GetAsync($"/api/v2/lists/{listId}");
        Assert.Equal(2000, (await ReadJson(list)).GetProperty("items").GetArrayLength());
    }

    // ---- CORS ----

    [Fact]
    public async Task Configured_origin_gets_cors_headers()
    {
        using var host = With(("Cors:AllowedOrigins:0", AllowedOrigin));
        using var client = host.CreateClient();

        using var response = await Send(client, HttpMethod.Get, "/health", AllowedOrigin);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(AllowedOrigin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    [Fact]
    public async Task Configured_origin_preflight_is_allowed()
    {
        using var host = With(("Cors:AllowedOrigins:0", AllowedOrigin));
        using var client = host.CreateClient();

        using var response = await Preflight(client, $"/api/v2/lists/{Guid.NewGuid()}/ops", AllowedOrigin);

        Assert.True(response.IsSuccessStatusCode, $"preflight returned {(int)response.StatusCode}");
        Assert.Equal(AllowedOrigin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Contains("POST", string.Join(",", response.Headers.GetValues("Access-Control-Allow-Methods")));
    }

    [Fact]
    public async Task Foreign_origin_gets_no_cors_headers()
    {
        using var host = With(("Cors:AllowedOrigins:0", AllowedOrigin));
        using var client = host.CreateClient();

        using var get = await Send(client, HttpMethod.Get, "/health", ForeignOrigin);
        using var post = await Send(client, HttpMethod.Post, "/api/v2/lists", ForeignOrigin);
        using var preflight = await Preflight(client, $"/api/v2/lists/{Guid.NewGuid()}/ops", ForeignOrigin);

        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(HttpStatusCode.Created, post.StatusCode);
        foreach (var response in new[] { get, post, preflight })
        {
            AssertNoCorsHeaders(response);
        }
    }

    [Fact]
    public async Task Without_configured_origins_no_origin_gets_cors_headers()
    {
        using var client = factory.CreateClient();

        using var get = await Send(client, HttpMethod.Get, "/health", AllowedOrigin);
        using var preflight = await Preflight(client, "/api/v2/lists", AllowedOrigin);

        AssertNoCorsHeaders(get);
        AssertNoCorsHeaders(preflight);
    }

    // ---- helpers ----

    /// <summary>JSON content that declares no length, so the client sends it chunked.</summary>
    private sealed class UnsizedContent : HttpContent
    {
        private readonly byte[] _bytes;

        public UnsizedContent(byte[] bytes)
        {
            _bytes = bytes;
            Headers.ContentType = new("application/json");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static void AssertNoCorsHeaders(HttpResponseMessage response) =>
        Assert.DoesNotContain(response.Headers, h => h.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, string origin)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Origin", origin);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> Preflight(HttpClient client, string url, string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, url);
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");
        return client.SendAsync(request);
    }

    /// <summary>A create-list body of exactly <paramref name="size"/> bytes (an ignored padding property fills it).</summary>
    private static ByteArrayContent PaddedBody(long size, Guid? id = null)
    {
        var head = "{\"id\":\"" + (id ?? Guid.NewGuid()) + "\",\"padding\":\"";
        const string tail = "\"}";
        var json = head + new string('x', (int)size - head.Length - tail.Length) + tail;
        var bytes = Encoding.UTF8.GetBytes(json);
        Assert.Equal(size, bytes.Length);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("application/json");
        return content;
    }

    private static Task<HttpResponseMessage> PostJson(HttpClient client, string url, string json) =>
        client.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    private static string Batch(params string[] ops) => "{\"ops\":[" + string.Join(",", ops) + "]}";

    private static string AddJson(string name, Guid? itemId = null) =>
        "{\"opId\":\"" + Guid.NewGuid() + "\",\"type\":\"add\",\"itemId\":\"" + (itemId ?? Guid.NewGuid()) + "\",\"name\":"
        + JsonSerializer.Serialize(name) + "}";

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await ReadJson(response);
        Assert.Equal((int)expected, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("title").GetString()));
    }
}
