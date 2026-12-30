using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Checkme.Tests;
using Microsoft.AspNetCore.Hosting;

namespace Checkme.API.Tests;

/// <summary>CM-103: every status and limit of the picture endpoints of api-v2.md, and what an op does to a picture.</summary>
public sealed class PictureEndpointsTests(CheckmeApiFactory factory) : IClassFixture<CheckmeApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    // ---- upload and read ----

    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/webp")]
    public async Task A_picture_is_stored_and_read_as_it_was_sent(string type)
    {
        var content = type == "image/jpeg" ? SamplePictures.Jpeg : SamplePictures.WebPExtended;
        var url = PictureUrl(await CreateList(), Guid.NewGuid());

        // What the sender calls it does not matter.
        using var put = await Put(url, content, "text/html");

        Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        Assert.Equal(url, put.Headers.Location?.OriginalString);
        Assert.Empty(await put.Content.ReadAsByteArrayAsync());
        using var get = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(type, get.Content.Headers.ContentType?.ToString());
        Assert.Equal(content, await get.Content.ReadAsByteArrayAsync());
        Assert.Equal("nosniff", Assert.Single(get.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("default-src 'none'; sandbox", Assert.Single(get.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("no-store", get.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task The_same_picture_again_is_200_and_another_one_under_its_id_409()
    {
        var url = PictureUrl(await CreateList(), Guid.NewGuid());
        using var first = await Put(url, SamplePictures.Jpeg);

        using var again = await Put(url, SamplePictures.Jpeg);
        using var other = await Put(url, SamplePictures.WebPLossy);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("picture_exists", (await Problem(other, HttpStatusCode.Conflict)).GetProperty("reason").GetString());
        Assert.Equal(SamplePictures.Jpeg, await _client.GetByteArrayAsync(url));
    }

    [Theory]
    [InlineData("<!doctype html><html><script>alert(1)</script></html>")]
    [InlineData("")]
    public async Task Html_named_jpg_is_refused_with_415_and_not_stored(string text)
    {
        var url = PictureUrl(await CreateList(), Guid.NewGuid());
        using var content = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        content.Headers.ContentType = new("image/jpeg");
        content.Headers.ContentDisposition = new("attachment") { FileName = "holiday.jpg" };

        using var response = await _client.PutAsync(url, content);

        await Problem(response, HttpStatusCode.UnsupportedMediaType);
        using var get = await _client.GetAsync(url);
        await Problem(get, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Unknown_lists_and_pictures_are_404()
    {
        var (listId, otherListId, pictureId) = (await CreateList(), await CreateList(), Guid.NewGuid());
        using var stored = await Put(PictureUrl(listId, pictureId), SamplePictures.Jpeg);
        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);

        foreach (var url in new[]
        {
            PictureUrl(Guid.NewGuid(), pictureId),
            PictureUrl(otherListId, pictureId), // the list is the secret
            PictureUrl(listId, Guid.NewGuid()),
            $"/api/v2/lists/{listId}/pictures/not-a-guid",
            $"/api/v2/lists/not-a-guid/pictures/{pictureId}",
        })
        {
            using var get = await _client.GetAsync(url);
            await Problem(get, HttpStatusCode.NotFound);
        }

        using var put = await Put(PictureUrl(Guid.NewGuid(), pictureId), SamplePictures.Jpeg);
        await Problem(put, HttpStatusCode.NotFound);
        using var badId = await Put($"/api/v2/lists/{listId}/pictures/not-a-guid", SamplePictures.Jpeg);
        await Problem(badId, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_empty_picture_id_is_400()
    {
        using var put = await Put(PictureUrl(await CreateList(), Guid.Empty), SamplePictures.Jpeg);

        await Problem(put, HttpStatusCode.BadRequest);
    }

    // ---- limits ----

    [Fact]
    public async Task One_megabyte_is_accepted_and_one_byte_more_is_413()
    {
        var listId = await CreateList();

        using var largest = await Put(PictureUrl(listId, Guid.NewGuid()), SamplePictures.JpegOf(1024 * 1024));
        using var tooLarge = await Put(PictureUrl(listId, Guid.NewGuid()), SamplePictures.JpegOf(1024 * 1024 + 1));

        Assert.Equal(HttpStatusCode.Created, largest.StatusCode);
        await Problem(tooLarge, HttpStatusCode.RequestEntityTooLarge);
    }

    [Theory]
    [InlineData(1024 * 1024, HttpStatusCode.Created)]
    [InlineData(1024 * 1024 + 1, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(3 * 1024 * 1024, HttpStatusCode.RequestEntityTooLarge)]
    public async Task The_limit_holds_for_a_body_sent_without_its_length(int length, HttpStatusCode expected)
    {
        // Needs a real Kestrel server, which cuts such a body off while it is read.
        using var host = new CheckmeApiFactory();
        host.UseKestrel(0);
        using var client = host.CreateClient();
        var listId = await CreateList(client);
        using var request = new HttpRequestMessage(HttpMethod.Put, PictureUrl(listId, Guid.NewGuid()))
        {
            Content = new ByteArrayContent(SamplePictures.JpegOf(length)),
        };
        request.Headers.TransferEncodingChunked = true;

        using var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        if (expected != HttpStatusCode.Created)
        {
            await Problem(response, expected);
        }
    }

    [Fact]
    public async Task A_body_that_says_it_is_too_long_can_be_sent_to_its_end()
    {
        // A proxy sends it to the end before it looks at the answer: a connection cut before that is a 502 to the caller.
        using var host = new CheckmeApiFactory();
        host.UseKestrel(0);
        using var client = host.CreateClient();
        var address = client.BaseAddress!;
        var url = PictureUrl(await CreateList(client), Guid.NewGuid());
        using var connection = new TcpClient();
        await connection.ConnectAsync(address.Host, address.Port);
        await using var stream = connection.GetStream();
        const int length = 16 * 1024 * 1024;

        await stream.WriteAsync(Encoding.ASCII.GetBytes($"PUT {url} HTTP/1.1\r\nHost: {address.Authority}\r\nContent-Length: {length}\r\n\r\n"));
        await stream.WriteAsync(new byte[length]);

        using var reader = new StreamReader(stream, Encoding.ASCII);
        Assert.StartsWith("HTTP/1.1 413 ", await reader.ReadLineAsync());
    }

    [Fact]
    public async Task Other_calls_keep_their_limit_of_256_KB()
    {
        using var response = await _client.PostAsync(
            $"/api/v2/lists/{await CreateList()}/ops", new StringContent(new string(' ', 256 * 1024 + 1), Encoding.UTF8, "application/json"));

        await Problem(response, HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task The_pictures_of_a_list_take_no_more_than_configured()
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("Pictures:MaxBytesPerList", "10000"));
        using var client = host.CreateClient();
        var (listId, milk, kept) = (await CreateList(client), Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, (await Upload(kept, 6000)).StatusCode);

        using var refused = await Upload(Guid.NewGuid(), 4001);
        Assert.Equal("pictures_full", (await Problem(refused, HttpStatusCode.Conflict)).GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Upload(kept, 6000)).StatusCode); // there already
        Assert.Equal(HttpStatusCode.Created, (await Upload(Guid.NewGuid(), 4000)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Upload(Guid.NewGuid(), 1000)).StatusCode);

        // Another list has room of its own, and a removed picture gives its room back.
        Assert.Equal(HttpStatusCode.Created, (await Put(PictureUrl(await CreateList(client), Guid.NewGuid()), SamplePictures.JpegOf(10000), client: client)).StatusCode);
        await Ops(client, listId, Add(milk, "Milk"), SetPicture(milk, kept), SetPicture(milk, null));
        Assert.Equal(HttpStatusCode.Created, (await Upload(Guid.NewGuid(), 6000)).StatusCode);

        Task<HttpResponseMessage> Upload(Guid id, int length) =>
            Put(PictureUrl(listId, id), SamplePictures.JpegOf(length), client: client);
    }

    [Fact]
    public async Task Uploads_count_towards_the_rate_limit()
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("RateLimiting:PermitLimit", "1").UseSetting("RateLimiting:Window", "01:00:00"));
        using var client = host.CreateClient();
        var url = PictureUrl(await CreateList(client), Guid.NewGuid());

        await Problem(await Put(url, SamplePictures.Jpeg, client: client), HttpStatusCode.TooManyRequests);
        await Problem(await client.GetAsync(url), HttpStatusCode.TooManyRequests);
    }

    // ---- the op ----

    [Fact]
    public async Task An_item_shows_its_picture_in_the_list_and_in_the_changes()
    {
        var (listId, milk, picture) = (await CreateList(), Guid.NewGuid(), Guid.NewGuid());
        using var put = await Put(PictureUrl(listId, picture), SamplePictures.Jpeg);

        var results = await Ops(_client, listId, Add(milk, "Milk"), SetPicture(milk, picture), SetPicture(milk, picture));

        Assert.Equal(["applied", "applied", "noop"], results.Select(r => r.GetProperty("status").GetString()));
        var list = await _client.GetFromJsonAsync<JsonElement>($"/api/v2/lists/{listId}");
        Assert.Equal(picture, Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("picture").GetGuid());
        var changes = (await _client.GetFromJsonAsync<JsonElement>($"/api/v2/lists/{listId}/changes?since=0")).GetProperty("changes");
        Assert.False(changes[0].GetProperty("item").TryGetProperty("picture", out _)); // absent, not null
        Assert.Equal("quantityChanged", changes[1].GetProperty("kind").GetString());
        Assert.Equal(picture, changes[1].GetProperty("item").GetProperty("picture").GetGuid());
    }

    [Theory]
    [InlineData("replaced")]
    [InlineData("cleared")]
    [InlineData("item removed")]
    public async Task A_picture_no_item_uses_any_more_is_gone_at_once_with_its_file(string how)
    {
        using var host = new CheckmeApiFactory(); // a picture folder of its own
        using var client = host.CreateClient();
        var (listId, milk) = (await CreateList(client), Guid.NewGuid());
        var (first, second) = (PictureUrl(listId, Guid.NewGuid()), PictureUrl(listId, Guid.NewGuid()));
        await Put(first, SamplePictures.Jpeg, client: client);
        await Ops(client, listId, Add(milk, "Milk"), SetPicture(milk, IdOf(first)));
        Assert.Single(Directory.GetFiles(host.PictureFolder));
        if (how == "replaced")
        {
            await Put(second, SamplePictures.WebPLossy, client: client);
        }

        var results = await Ops(client, listId, how switch
        {
            "replaced" => SetPicture(milk, IdOf(second)),
            "cleared" => SetPicture(milk, null),
            _ => new { opId = Guid.NewGuid(), type = "remove", itemId = milk },
        });

        Assert.Equal("applied", Assert.Single(results).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(first)).StatusCode);
        Assert.Equal(how == "replaced" ? HttpStatusCode.OK : HttpStatusCode.NotFound, (await client.GetAsync(second)).StatusCode);
        Assert.Equal(how == "replaced" ? 1 : 0, Directory.GetFiles(host.PictureFolder).Length);
    }

    [Fact]
    public async Task An_op_with_a_picture_that_was_not_uploaded_is_rejected_and_a_malformed_one_400()
    {
        var (listId, milk) = (await CreateList(), Guid.NewGuid());

        var results = await Ops(_client, listId, Add(milk, "Milk"), SetPicture(milk, Guid.NewGuid()));

        Assert.Equal("rejected", results[1].GetProperty("status").GetString());
        Assert.Equal("picture_not_found", results[1].GetProperty("reason").GetString());
        foreach (var picture in new object[] { Guid.Empty, "abc", 5 })
        {
            using var response = await _client.PostAsJsonAsync($"/api/v2/lists/{listId}/ops", new
            {
                ops = new[] { new { opId = Guid.NewGuid(), type = "setPicture", itemId = milk, picture } },
            });
            await Problem(response, HttpStatusCode.BadRequest);
        }
    }

    // ---- helpers ----

    private static string PictureUrl(Guid listId, Guid pictureId) => $"/api/v2/lists/{listId}/pictures/{pictureId}";

    private static Guid IdOf(string pictureUrl) => Guid.Parse(pictureUrl[^36..]);

    private static object Add(Guid itemId, string name) => new { opId = Guid.NewGuid(), type = "add", itemId, name };

    private static object SetPicture(Guid itemId, Guid? picture) => picture is null
        ? new { opId = Guid.NewGuid(), type = "setPicture", itemId }
        : new { opId = Guid.NewGuid(), type = "setPicture", itemId, picture };

    private async Task<Guid> CreateList(HttpClient? client = null)
    {
        using var response = await (client ?? _client).PostAsync("/api/v2/lists", content: null);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> Put(string url, byte[] content, string type = "image/jpeg", HttpClient? client = null)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue(type);
        return (client ?? _client).PutAsync(url, body);
    }

    private static async Task<List<JsonElement>> Ops(HttpClient client, Guid listId, params object[] ops)
    {
        using var response = await client.PostAsJsonAsync($"/api/v2/lists/{listId}/ops", new { ops });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("results").EnumerateArray()];
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)expected, problem.GetProperty("status").GetInt32());
        return problem;
    }
}
