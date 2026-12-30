using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Checkme.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Checkme.API.Tests;

/// <summary>CM-141: "Internal calls" of api-v2.md.</summary>
public sealed class InternalEndpointsTests(CheckmeApiFactory factory) : IClassFixture<CheckmeApiFactory>
{
    private const string Key = "the-key-of-the-gateway";
    private const string Delete = "/api/internal/delete-documents";
    private const string PictureBytes = "/api/internal/picture-bytes";

    [Theory]
    [InlineData(Delete)]
    [InlineData(PictureBytes)]
    public async Task Without_the_key_nothing_happens(string path)
    {
        using var host = With(("Access:ApiKey", Key));
        using var client = host.CreateClient();
        var list = await NewList(client);
        var body = new { lists = new[] { list }, stores = Array.Empty<Guid>() };

        foreach (var key in new[] { null, "", "the-key", Key + "x", Key.ToUpperInvariant() })
        {
            using var response = await Post(client, path, body, key);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        // Without a key in the configuration there are no such calls, also not for an empty one.
        foreach (var configured in new[] { "", " " })
        {
            using var without = With(("Access:ApiKey", configured));
            using var other = without.CreateClient();
            foreach (var key in new[] { null, "", " ", Key })
            {
                using var response = await Post(other, path, body, key);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v2/lists/{list}")).StatusCode);
    }

    [Fact]
    public async Task Documents_are_deleted_for_good_and_again_is_fine()
    {
        using var host = With(("Access:ApiKey", Key));
        using var client = host.CreateClient();
        var (list, kept, store) = (await NewList(client), await NewList(client), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v2/stores", new { id = store, name = "Shop" })).StatusCode);

        foreach (var body in new object[]
        {
            new { lists = new[] { list, Guid.NewGuid() }, stores = new[] { store }, more = true },
            new { lists = new[] { list, Guid.NewGuid() }, stores = new[] { store } },
            new { lists = Array.Empty<Guid>(), stores = Array.Empty<Guid>(), more = false },
        })
        {
            using var response = await Post(client, Delete, body);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        foreach (var path in new[] { $"lists/{list}", $"lists/{list}/changes?since=0", $"lists/{list}/events", $"stores/{store}" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v2/{path}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v2/lists/{kept}")).StatusCode);
    }

    [Fact]
    public async Task The_size_of_the_pictures_of_lists_is_told()
    {
        using var host = With(("Access:ApiKey", Key));
        using var client = host.CreateClient();
        var (first, second, picture) = (await NewList(client), await NewList(client), Guid.NewGuid());
        await Upload(client, first, picture, SamplePictures.Jpeg);
        await Upload(client, second, Guid.NewGuid(), SamplePictures.WebPLossy);

        Assert.Equal(SamplePictures.Jpeg.Length + SamplePictures.WebPLossy.Length, await Bytes(new { lists = new[] { first, second } }));
        Assert.Equal(SamplePictures.WebPLossy.Length, await Bytes(new { lists = new[] { first, second }, except = new { list = first, picture } }));
        Assert.Equal(0, await Bytes(new { lists = Array.Empty<Guid>() }));

        async Task<long> Bytes(object body)
        {
            using var response = await Post(client, PictureBytes, body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bytes").GetInt64();
        }
    }

    [Theory]
    [InlineData(Delete, "{}")]
    [InlineData(Delete, """{"lists":[]}""")]
    [InlineData(Delete, """{"lists":["x"],"stores":[]}""")]
    [InlineData(Delete, """{"lists":[],"stores":[],"more":"yes"}""")]
    [InlineData(PictureBytes, "{}")]
    [InlineData(PictureBytes, "")]
    public async Task A_malformed_body_is_400(string path, string body)
    {
        using var host = With(("Access:ApiKey", Key));
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Api-Key", Key);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task The_gateways_calls_use_up_nobodys_rate_limit_and_guessing_the_key_does()
    {
        using var host = With(("Access:ApiKey", Key), ("RateLimiting:PermitLimit", "3"), ("RateLimiting:Window", "01:00:00"));
        using var client = host.CreateClient();
        var nothing = new { lists = Array.Empty<Guid>(), stores = Array.Empty<Guid>() };

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await Post(client, Delete, nothing)).StatusCode);
        }

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Post(client, Delete, nothing, "guess")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Post(client, Delete, nothing, "guess")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync($"/api/v2/lists/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(client, Delete, nothing)).StatusCode);
    }

    // ---- Helpers

    private WebApplicationFactory<Program> With(params (string Key, string Value)[] settings) =>
        factory.WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        });

    private static Task<HttpResponseMessage> Post(HttpClient client, string path, object body, string? key = Key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (key is not null)
        {
            request.Headers.Add("X-Api-Key", key);
        }

        return client.SendAsync(request);
    }

    private static async Task<Guid> NewList(HttpClient client)
    {
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v2/lists", new { id })).StatusCode);
        return id;
    }

    private static async Task Upload(HttpClient client, Guid list, Guid picture, byte[] content) =>
        Assert.Equal(HttpStatusCode.Created, (await client.PutAsync($"/api/v2/lists/{list}/pictures/{picture}", new ByteArrayContent(content))).StatusCode);
}
