using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>
/// CM-141 with the real Checkme.API behind the gateway: what is in the documents of a deleted party is gone, the pictures of
/// a party have a limit, and documents without a party can be closed.
/// </summary>
public sealed class ContentsTests : IAsyncLifetime
{
    private const string Me = "/accounts/v1/me";
    private CheckmeApiProcess _api = null!;

    public async Task InitializeAsync() => _api = await CheckmeApiProcess.StartAsync();

    public Task DisposeAsync()
    {
        _api.Dispose();
        return Task.CompletedTask;
    }

    // ---- Deleting

    [Theory]
    [InlineData("party")]
    [InlineData("account")]
    public async Task Nothing_of_a_deleted_party_is_left_in_Checkme_API(string what)
    {
        using var host = Host();
        host.UseKestrel();
        var (anna, boris, guest) = (await host.SignedIn("Anna"), await host.SignedIn("Boris"), host.Browser());
        var (party, other) = (await CreateParty(anna), await CreateParty(boris));
        var shared = await NewDocument(anna, party, "lists", "Tomatoes", "link");
        var ended = await NewDocument(anna, party, "lists", "Aubergines", "members");
        var store = await NewDocument(anna, party, "stores", "Greengrocer", "link");
        var kept = await NewDocument(boris, other, "lists", "Kept milk", "link");
        Assert.Equal(3, _api.PictureCount());

        // Ending one closes it and deletes nothing.
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{party}/documents/{ended}")).StatusCode);
        await (await anna.GetAsync($"/api/v2/lists/{ended}")).IsProblem(HttpStatusCode.NotFound, "not_found");
        Assert.Equal(HttpStatusCode.OK, (await _api.Client.GetAsync($"/api/v2/lists/{ended}")).StatusCode);

        // The one shared by link can be used until its party goes.
        Assert.Equal(HttpStatusCode.OK, (await guest.PostAsync($"/api/v2/lists/{shared}/ops", Add("Tomato soup"))).StatusCode);
        Assert.Contains("Tomato soup", await guest.GetStringAsync($"/api/v2/lists/{shared}"));
        foreach (var name in new[] { "Tomato", "Aubergines", "Greengrocer" })
        {
            Assert.Contains(name, _api.DatabaseText());
        }

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(what == "party" ? party : Me)).StatusCode);

        await Deleted(host, 1);
        var left = _api.DatabaseText();
        foreach (var name in new[] { "Tomato", "Aubergines", "Greengrocer" })
        {
            Assert.DoesNotContain(name, left);
        }

        Assert.Contains("Kept milk", left);
        Assert.Equal(1, _api.PictureCount());
        foreach (var path in new[] { $"lists/{shared}", $"lists/{ended}", $"stores/{store}" })
        {
            await (await guest.GetAsync($"/api/v2/{path}")).IsProblem(HttpStatusCode.NotFound, "not_found");
            Assert.Equal(HttpStatusCode.NotFound, (await _api.Client.GetAsync($"/api/v2/{path}")).StatusCode);
        }

        Assert.Contains("Kept milk", await guest.GetStringAsync($"/api/v2/lists/{kept}"));
        Assert.DoesNotContain(host.Log.Entries, entry => entry.Contains(CheckmeApiProcess.ApiKey));
        Assert.DoesNotContain(host.Log.Entries, entry => entry.Contains("ContentsSync") && entry.Contains($"{shared}"));
    }

    [Fact]
    public async Task With_Checkme_API_down_the_party_is_deleted_and_its_contents_as_soon_as_it_is_back()
    {
        using var host = Host();
        var anna = await host.SignedIn("Anna");
        var party = await CreateParty(anna);
        await NewDocument(anna, party, "lists", "Tomatoes", "members");
        await host.StopAsync();

        // Nothing answers at this address. The same as a gateway that has no key yet.
        var nowhere = ("ReverseProxy:Clusters:checkme:Destinations:local:Address", (string?)"http://127.0.0.1:9");
        await using (var cutOff = host.Create([.. Settings, nowhere]))
        {
            anna = host.Browser(gateway: cutOff);
            await AccountsHost.SignIn(anna, "Anna");
            Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(party)).StatusCode);
            await Eventually.True(() => host.Log.Entries.Any(entry => entry.StartsWith("Warning Checkme.Gateway.Accounts.ContentsSync")), "a warning");
            await (await anna.GetAsync(party)).IsProblem(HttpStatusCode.NotFound, "not_found");
        }

        Assert.Contains("Tomatoes", _api.DatabaseText());

        // The next gateway knows from the database what is still to do.
        await using var gateway = host.Create(Settings);
        _ = gateway.Services;
        await Eventually.True(() => _api.PictureCount() == 0 && !_api.DatabaseText().Contains("Tomatoes"), "the deletion");
    }

    [Theory]
    [InlineData("/api/internal/delete-documents")]
    [InlineData("/API/Internal/delete-documents")]
    [InlineData("/api/v2/../internal/delete-documents")]
    [InlineData("/api/v2/%2e%2e/internal/delete-documents")]
    [InlineData("/api/v2/..%2finternal/delete-documents")]
    [InlineData("/api/v2/%252e%252e/internal/delete-documents")]
    [InlineData("/api/v2/lists/../../internal/delete-documents")]
    [InlineData("/openapi/../api/internal/delete-documents")]
    [InlineData("/openapi/%2e%2e/api/internal/delete-documents")]
    [InlineData("/openapi/..%2fapi/internal/delete-documents")]
    [InlineData("//api/internal/delete-documents")]
    [InlineData("/health/../api/internal/delete-documents")]
    public async Task Nobody_reaches_the_internal_calls_through_the_gateway_not_even_with_the_key(string path)
    {
        var id = Guid.NewGuid();
        await (await _api.Client.PostAsJsonAsync("/api/v2/lists", new { id })).Json(HttpStatusCode.Created);
        foreach (var enabled in new[] { "true", null })
        {
            using var host = Host(("Accounts:Enabled", enabled));
            host.UseKestrel();
            var browser = host.Browser();
            var uri = new Uri(browser.BaseAddress!.GetLeftPart(UriPartial.Authority) + path, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(new { lists = new[] { id }, stores = Array.Empty<Guid>() }) };
            request.Headers.Add("X-Api-Key", CheckmeApiProcess.ApiKey);

            using var response = await browser.SendAsync(request);

            Assert.False(response.IsSuccessStatusCode, $"{response.StatusCode}");
            Assert.Equal(HttpStatusCode.OK, (await _api.Client.GetAsync($"/api/v2/lists/{id}")).StatusCode);
        }
    }

    // ---- The limit on pictures

    [Fact]
    public async Task The_pictures_of_a_party_take_so_much_together_and_no_more()
    {
        var size = (await ForwardingFixture.PictureBody().ReadAsByteArrayAsync()).Length;
        using var host = Host(("Accounts:Limits:PictureBytesPerParty", $"{3 * size}"));
        host.UseKestrel();
        var (anna, boris, guest) = (await host.SignedIn("Anna"), await host.SignedIn("Boris"), host.Browser());
        var (party, other) = (await CreateParty(anna), await CreateParty(boris));
        var first = await NewDocument(anna, party, "lists", "Milk", "members"); // each with one picture
        var second = await NewDocument(anna, party, "lists", "Bread", "link");
        var picture = $"/api/v2/lists/{first}/pictures/{Guid.NewGuid()}";
        Assert.Equal(HttpStatusCode.Created, (await anna.PutAsync(picture, ForwardingFixture.PictureBody())).StatusCode);

        // Full: for members, for a guest, however the address is written, and also when the list with the pictures has ended.
        foreach (var round in new[] { 1, 2 })
        {
            await IsFull(await anna.PutAsync($"/api/v2/lists/{second}/pictures/{Guid.NewGuid()}", ForwardingFixture.PictureBody()));
            await IsFull(await guest.PutAsync($"/API/v2/Lists/{second:N}/PICTURES/{Guid.NewGuid():N}/", ForwardingFixture.PictureBody()));
            await IsFull(await guest.PutAsync($"/api/v2/lists/{second}/pictures/{Guid.NewGuid()}", new Unsized(ForwardingFixture.PictureBody())));
            if (round == 1)
            {
                // A repeated request is no other picture. Another party has its own room, and everything else works.
                Assert.Equal(HttpStatusCode.OK, (await anna.PutAsync(picture, ForwardingFixture.PictureBody())).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync(picture)).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await anna.PostAsync($"/api/v2/lists/{first}/ops", Add("Eggs"))).StatusCode);
                await NewDocument(boris, other, "lists", "Milk", "members");
                Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{party}/documents/{first}")).StatusCode);
            }
        }

        Assert.Equal(4, _api.PictureCount());

        static async Task IsFull(HttpResponseMessage response)
        {
            // Browsers know "reason" from the limit of a single list, and give up on both alike.
            var problem = await response.Json(HttpStatusCode.Conflict);
            Assert.Equal("pictures_full", problem.GetProperty("code").GetString());
            Assert.Equal("pictures_full", problem.GetProperty("reason").GetString());
        }
    }

    [Fact]
    public async Task There_is_room_again_when_an_item_gives_up_its_picture()
    {
        var size = (await ForwardingFixture.PictureBody().ReadAsByteArrayAsync()).Length;
        using var host = Host(("Accounts:Limits:PictureBytesPerParty", $"{size}"));
        host.UseKestrel();
        var anna = await host.SignedIn("Anna");
        var list = await NewDocument(anna, await CreateParty(anna), "lists", "Milk", "members");
        var next = $"/api/v2/lists/{list}/pictures/{Guid.NewGuid()}";
        await (await anna.PutAsync(next, ForwardingFixture.PictureBody())).IsProblem(HttpStatusCode.Conflict, "pictures_full");

        var item = (await (await anna.GetAsync($"/api/v2/lists/{list}")).Json(HttpStatusCode.OK)).GetProperty("items")[0].GetProperty("id").GetGuid();
        await Ops(anna, "lists", list, new { opId = Guid.NewGuid(), type = "remove", itemId = item });

        Assert.Equal(HttpStatusCode.Created, (await anna.PutAsync(next, ForwardingFixture.PictureBody())).StatusCode);
    }

    // ---- Lists and stores without a party

    [Fact]
    public async Task Lists_and_stores_without_a_party_are_closed_when_the_operator_says_so()
    {
        var (list, store) = (Guid.NewGuid(), Guid.NewGuid());
        await (await _api.Client.PostAsJsonAsync("/api/v2/lists", new { id = list })).Json(HttpStatusCode.Created);
        await (await _api.Client.PostAsJsonAsync("/api/v2/stores", new { id = store, name = "Shop" })).Json(HttpStatusCode.Created);
        string[] calls = [$"GET lists/{list}", $"GET lists/{list}/changes?since=0", $"GET lists/{list}/events", $"POST lists/{list}/ops",
            $"PUT lists/{list}/pictures/{Guid.NewGuid()}", $"GET stores/{store}", $"POST stores/{store}/ops"];

        using (var open = Host())
        {
            Assert.Equal(HttpStatusCode.OK, (await open.Browser().GetAsync($"/api/v2/lists/{list}")).StatusCode);
        }

        using var host = Host(("Accounts:CloseUnregistered", "true"));
        var anna = await host.SignedIn("Anna");
        foreach (var caller in new[] { anna, host.Browser() })
        {
            foreach (var call in calls.Select(call => call.Split(' ')))
            {
                using var request = new HttpRequestMessage(new HttpMethod(call[0]), $"/api/v2/{call[1]}");
                await (await caller.SendAsync(request)).IsProblem(HttpStatusCode.NotFound, "not_found");
            }
        }

        // Registered ones are not concerned; one from before accounts is open again when a party takes it.
        var party = await CreateParty(anna);
        var mine = await NewDocument(anna, party, "lists", "Milk", "link");
        Assert.Equal(HttpStatusCode.OK, (await host.Browser().GetAsync($"/api/v2/lists/{mine}")).StatusCode);
        await (await Put(anna, party, list, new { kind = "list", name = "Old", access = "members", feedsInventory = false })).Json(HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync($"/api/v2/lists/{list}")).StatusCode);
    }

    [Fact]
    public async Task With_accounts_off_nothing_is_closed()
    {
        var list = Guid.NewGuid();
        await (await _api.Client.PostAsJsonAsync("/api/v2/lists", new { id = list })).Json(HttpStatusCode.Created);
        using var host = Host(("Accounts:Enabled", null), ("Accounts:CloseUnregistered", "true"));

        Assert.Equal(HttpStatusCode.OK, (await host.Browser().GetAsync($"/api/v2/lists/{list}")).StatusCode);
    }

    // ---- Helpers

    private (string Key, string? Value)[] Settings =>
        [("Accounts:CheckmeApiKey", CheckmeApiProcess.ApiKey), ("ReverseProxy:Clusters:checkme:Destinations:local:Address", _api.Address)];

    private AccountsHost Host(params (string Key, string? Value)[] settings) => new([.. Settings, .. settings]);

    private static Task Deleted(AccountsHost host, int parties) => Eventually.True(
        async () => await host.WithDatabase(db => db.DeletedParties.CountAsync(p => p.ContentsDeleted)) == parties, "the confirmation");

    /// <summary>A list with one item of that name, which has a picture, or a store of that name.</summary>
    private static async Task<Guid> NewDocument(HttpClient member, string party, string collection, string name, string access)
    {
        var id = Guid.NewGuid();
        await (await Put(member, party, id, new { kind = collection.TrimEnd('s'), name, access, feedsInventory = false })).Json(HttpStatusCode.Created);
        await (await member.PostAsJsonAsync($"/api/v2/{collection}", new { id, name })).Json(HttpStatusCode.Created);
        if (collection == "lists")
        {
            var (item, picture) = (Guid.NewGuid(), Guid.NewGuid());
            Assert.Equal(HttpStatusCode.Created, (await member.PutAsync($"/api/v2/lists/{id}/pictures/{picture}", ForwardingFixture.PictureBody())).StatusCode);
            await Ops(member, collection, id,
                new { opId = Guid.NewGuid(), type = "add", itemId = item, name },
                new { opId = Guid.NewGuid(), type = "setPicture", itemId = item, picture });
        }

        return id;
    }

    private static HttpContent Add(string name) =>
        JsonContent.Create(new { ops = new[] { new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name } } });

    private static async Task Ops(HttpClient caller, string collection, Guid id, params object[] ops) =>
        Assert.All(
            (await (await caller.PostAsJsonAsync($"/api/v2/{collection}/{id}/ops", new { ops })).Json(HttpStatusCode.OK)).GetProperty("results").EnumerateArray(),
            result => Assert.Equal("applied", result.GetProperty("status").GetString()));

    /// <summary>A body that does not say how long it is.</summary>
    private sealed class Unsized(HttpContent inner) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => inner.CopyToAsync(stream);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
