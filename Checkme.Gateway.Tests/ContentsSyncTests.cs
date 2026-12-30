using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Checkme.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>CM-141: what the gateway tells Checkme.API by itself ("What Checkme.API gets" of docs/accounts-v1.md).</summary>
public sealed class ContentsSyncTests : IAsyncLifetime
{
    private const string Key = "the-key-of-checkme-api";
    private const string Delete = "/api/internal/delete-documents";
    private FakeService _checkme = null!;
    private AccountsHost _host = null!;

    public async Task InitializeAsync()
    {
        _checkme = await FakeService.StartAsync();
        _host = new AccountsHost(Settings);
    }

    public async Task DisposeAsync()
    {
        _host.Dispose();
        await _checkme.DisposeAsync();
    }

    [Fact]
    public async Task A_deletion_is_repeated_until_Checkme_API_has_it()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var (list, store) = (await Register(anna, party, "list"), await Register(anna, party, "store"));
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{party}/documents/{store}")).StatusCode); // ended ones too
        await _checkme.StopAsync();

        // The person does not wait for Checkme.API.
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(party)).StatusCode);
        await Eventually.True(() => _host.Log.Entries.Any(entry => entry.StartsWith("Warning Checkme.Gateway.Accounts.ContentsSync")), "a warning");
        var refusals = 0;
        _checkme.Answer = _ => Task.FromResult(Interlocked.Increment(ref refusals) switch { 1 => 503, 2 => 401, _ => 204 });
        await _checkme.ListenAsync();

        await Confirmed(party);
        Assert.Equal(3, _checkme.Calls.Count);
        Assert.All(_checkme.Calls, call =>
        {
            Assert.Equal($"POST {Delete}", $"{call.Method} {call.Target}");
            Assert.Equal(Key, call.Headers["X-Api-Key"]);
            Assert.Equal($$"""{"lists":["{{list}}"],"stores":["{{store}}"],"more":false}""", call.Body);
        });
        await Eventually.True(() => _host.Log.Entries.Any(entry => entry.Contains("Checkme.API knows all parties again")), "the all-clear");
        Assert.Single(_host.Log.Entries, entry => entry.StartsWith("Warning Checkme.Gateway.Accounts.ContentsSync"));
        Assert.DoesNotContain(_host.Log.Entries, entry => entry.Contains(Key));
        Assert.DoesNotContain(_host.Log.Entries, entry => entry.Contains("ContentsSync") && (entry.Contains($"{list}") || entry.Contains($"{store}")));
    }

    [Fact]
    public async Task Many_documents_go_in_several_calls_and_a_party_without_any_needs_none()
    {
        var anna = await _host.SignedIn("Anna");
        var (empty, party) = (await CreateParty(anna), await CreateParty(anna));
        var lists = new List<Guid>();
        for (var i = 0; i < 120; i++)
        {
            lists.Add(await Register(anna, party, "list"));
        }

        await anna.DeleteAsync(empty);
        await Confirmed(empty);
        Assert.Empty(_checkme.Calls);
        await anna.DeleteAsync(party);
        await Confirmed(party);

        Assert.Equal(3, _checkme.Calls.Count);
        Assert.Equal(lists.Order(), _checkme.Calls
            .SelectMany(call => JsonDocument.Parse(call.Body).RootElement.GetProperty("lists").EnumerateArray().Select(id => id.GetGuid()))
            .Order());
        Assert.Equal([true, true, false], _checkme.Calls.Select(call => JsonDocument.Parse(call.Body).RootElement.GetProperty("more").GetBoolean()));
    }

    /// <summary>One made by a call that was let in before would otherwise stay for good.</summary>
    [Fact]
    public async Task A_list_being_created_when_its_party_is_deleted_is_waited_for()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var list = await Register(anna, party, "list");
        var (arrived, goOn) = (new TaskCompletionSource(), new TaskCompletionSource());
        _checkme.Answer = async call =>
        {
            if (call.Target == "/api/v2/lists")
            {
                arrived.TrySetResult();
                await goOn.Task;
            }

            return 204;
        };
        var creating = anna.PostAsJsonAsync("/api/v2/lists", new { id = list });
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(party)).StatusCode);
        await (await anna.PostAsJsonAsync("/api/v2/lists", new { id = list })).IsProblem(HttpStatusCode.Forbidden, "not_registered");
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        Assert.DoesNotContain(_checkme.Calls, call => call.Target == Delete);

        goOn.SetResult();
        Assert.Equal(HttpStatusCode.NoContent, (await creating).StatusCode);
        await Confirmed(party);
        Assert.Equal(Delete, _checkme.Calls[^1].Target);
    }

    [Fact]
    public async Task Without_a_key_nothing_is_sent_and_the_first_start_with_one_does_what_was_left()
    {
        await using var checkme = await FakeService.StartAsync();
        using var host = new AccountsHost(("ReverseProxy:Clusters:checkme:Destinations:local:Address", checkme.Address));
        var anna = await host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var list = await Register(anna, party, "list");
        await anna.DeleteAsync(party);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Empty(checkme.Calls);
        Assert.Contains(host.Log.Entries, entry => entry.StartsWith("Warning") && entry.Contains("Accounts:CheckmeApiKey is not set"));

        // As if the deletion were from before this version, whose database did not note such a thing.
        await host.WithDatabase(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("Exports");
            return 0;
        });
        await using var gateway = host.Create(("Accounts:CheckmeApiKey", Key), ("ReverseProxy:Clusters:checkme:Destinations:local:Address", checkme.Address));
        _ = gateway.Services;

        await Eventually.True(() => checkme.Calls.Count == 1, "the deletion");
        Assert.Contains($"{list}", checkme.Calls[0].Body);
        await Eventually.True(() => host.WithDatabase(db => db.DeletedParties.AllAsync(p => p.ContentsDeleted)), "the confirmation");
    }

    [Fact]
    public async Task A_picture_waits_until_Checkme_API_says_how_much_there_is()
    {
        using var host = new AccountsHost([.. Settings, ("Accounts:Limits:PictureBytesPerParty", "1000")]);
        var anna = await host.SignedIn("Anna");
        var list = await Register(anna, await CreateParty(anna), "list");
        var picture = $"/api/v2/lists/{list}/pictures/{Guid.NewGuid()}";

        _checkme.Answer = _ => Task.FromResult(401);
        await (await anna.PutAsync(picture, ForwardingFixture.PictureBody())).IsProblem(HttpStatusCode.BadGateway, "service_unavailable");
        Assert.Equal("/api/internal/picture-bytes", Assert.Single(_checkme.Calls).Target);
        await _checkme.StopAsync();
        await (await anna.PutAsync(picture, ForwardingFixture.PictureBody())).IsProblem(HttpStatusCode.BadGateway, "service_unavailable");
    }

    // ---- Helpers

    private (string Key, string? Value)[] Settings =>
        [("Accounts:CheckmeApiKey", Key), ("ReverseProxy:Clusters:checkme:Destinations:local:Address", _checkme.Address)];

    private static async Task<Guid> Register(HttpClient member, string party, string kind)
    {
        var id = Guid.NewGuid();
        await (await Put(member, party, id, new { kind, name = "Weekly", access = "members", feedsInventory = false })).Json(HttpStatusCode.Created);
        return id;
    }

    private Task Confirmed(string party)
    {
        var id = Guid.Parse(party.Split('/')[^1]);
        return Eventually.True(() => _host.WithDatabase(db => db.DeletedParties.AnyAsync(p => p.Id == id && p.ContentsDeleted)), "the confirmation");
    }
}
