using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>CM-094: what the gateway tells InventoryService by itself ("What InventoryService gets" of docs/accounts-v1.md).</summary>
public sealed class InventorySyncTests : IAsyncLifetime
{
    private const string Key = "the-key-of-the-inventory-service";
    private FakeService _inventory = null!;
    private AccountsHost _host = null!;

    public async Task InitializeAsync()
    {
        _inventory = await FakeService.StartAsync();
        _host = new AccountsHost(Settings);
    }

    public async Task DisposeAsync()
    {
        _host.Dispose();
        await _inventory.DisposeAsync();
    }

    [Fact]
    public async Task The_lists_that_feed_the_inventory_are_sent_with_every_change_the_oldest_first()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var (first, second, third) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        await Register(anna, party, first, feeds: true);
        await Told(party, first);
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        await Register(anna, party, second, feeds: false);
        await Register(anna, party, third, feeds: true);
        await Told(party, first, third);
        await (await Put(anna, party, Guid.NewGuid(), new { kind = "store", name = "Shop", access = "link" })).Json(HttpStatusCode.Created);
        await Register(anna, party, second, feeds: true);
        await Eventually.True(() => Last(party) is { } body && body.StartsWith($$"""{"listIds":["{{first}}",""") && body.Contains($"{second}"), "three lists");
        await Register(anna, party, second, feeds: false);
        await Register(anna, party, first, feeds: false);
        await Told(party, third);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{party}/documents/{third}")).StatusCode);
        await Told(party);

        Assert.All(_inventory.Calls, call =>
        {
            Assert.Equal(Key, call.Headers["X-Api-Key"]);
            Assert.StartsWith("application/json", call.Headers["Content-Type"]);
        });
    }

    [Fact]
    public async Task What_InventoryService_misses_is_repeated_until_it_has_it()
    {
        var anna = await _host.SignedIn("Anna");
        var (party, doomed) = (await CreateParty(anna), await CreateParty(anna));
        await _inventory.StopAsync();

        // The person does not wait for InventoryService.
        var list = Guid.NewGuid();
        await Register(anna, party, list, feeds: true);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(doomed)).StatusCode);
        await Eventually.True(() => _host.Log.Entries.Any(entry => entry.StartsWith("Warning Checkme.Gateway.Accounts.InventorySync")), "a warning");
        await _inventory.ListenAsync();

        await Told(party, list);
        await Eventually.True(() => _inventory.Calls.Any(call => call.ToString() == $"DELETE {Internal(doomed)}"), "the deletion");
        await Eventually.True(() => _host.Log.Entries.Any(entry => entry.Contains("knows all parties again")), "the all-clear");
        Assert.Single(_host.Log.Entries, entry => entry.StartsWith("Warning Checkme.Gateway.Accounts.InventorySync"));
        Assert.DoesNotContain(_host.Log.Entries, entry => entry.Contains(Key));
        Assert.DoesNotContain(_host.Log.Entries, entry => entry.Contains("InventorySync") && entry.Contains($"{list}"));
    }

    [Theory]
    [InlineData(503)]
    [InlineData(404)]
    [InlineData(302)]
    public async Task A_party_that_is_refused_does_not_hold_up_the_others(int status)
    {
        var anna = await _host.SignedIn("Anna");
        var (broken, sound) = (await CreateParty(anna), await CreateParty(anna));
        var refuse = true;
        _inventory.Answer = call => Task.FromResult(Volatile.Read(ref refuse) && call.Target.StartsWith(Internal(broken)) ? status : 204);
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());

        await Register(anna, broken, first, feeds: true);
        await Eventually.True(() => Attempts(broken) >= 1, "the first attempt");
        await Register(anna, sound, second, feeds: true);
        await Told(sound, second);
        await Eventually.True(() => Attempts(broken) >= 3, "more attempts");

        Volatile.Write(ref refuse, false);
        await Eventually.True(() => _host.Log.Entries.Any(entry => entry.Contains("knows all parties again")), "the all-clear");
        var attempts = Attempts(broken);
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        Assert.Equal(attempts, Attempts(broken));
        Assert.Equal(1, Attempts(sound));
    }

    [Fact]
    public async Task At_its_start_the_gateway_sends_all_parties_and_the_deletions_not_confirmed()
    {
        var anna = await _host.SignedIn("Anna");
        var (party, empty, confirmed, open) = (await CreateParty(anna), await CreateParty(anna), await CreateParty(anna), await CreateParty(anna));
        var list = Guid.NewGuid();
        await Register(anna, party, list, feeds: true);
        await Told(party, list);
        await anna.DeleteAsync(confirmed);
        await Eventually.True(() => _host.WithDatabase(db => db.DeletedParties.AnyAsync(p => p.InventoryDeleted)), "the first deletion");
        _inventory.Answer = _ => Task.FromResult(503);
        await anna.DeleteAsync(open);
        await Eventually.True(() => _inventory.Calls.Any(call => call.ToString() == $"DELETE {Internal(open)}"), "the second deletion");

        // Another InventoryService, so that only the second gateway's calls are seen.
        await using var inventory = await FakeService.StartAsync();
        await using var gateway = _host.Create([.. Settings, ("ReverseProxy:Clusters:inventory:Destinations:local:Address", inventory.Address)]);
        _ = gateway.Services;
        await Eventually.True(() => inventory.Calls.Count >= 3, "three calls");
        await Task.Delay(TimeSpan.FromMilliseconds(300));

        Assert.Equal(
            new[]
            {
                $"DELETE {Internal(open)}",
                $$"""PUT {{Internal(party)}}/intake-lists {"listIds":["{{list}}"]}""",
                $$"""PUT {{Internal(empty)}}/intake-lists {"listIds":[]}""",
            }.Order(),
            inventory.Calls.Select(call => call.ToString()).Order());
        await Eventually.True(() => _host.WithDatabase(async db => !await db.DeletedParties.AnyAsync(p => !p.InventoryDeleted)), "the confirmation");
    }

    [Fact]
    public async Task A_call_let_in_before_the_party_was_deleted_ends_before_its_stock_is_deleted()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var items = $"/parties/{party.Split('/')[^1]}/inventory/api/Items";
        var (arrived, goOn) = (new TaskCompletionSource(), new TaskCompletionSource());
        _inventory.Answer = async call =>
        {
            if (call.Target == "/api/Items")
            {
                arrived.TrySetResult();
                await goOn.Task;
            }

            return 204;
        };
        var running = anna.GetAsync(items);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(party)).StatusCode);
        await (await anna.GetAsync(items)).IsProblem(HttpStatusCode.NotFound, "not_found");
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        Assert.DoesNotContain(_inventory.Calls, call => call.Method == "DELETE");

        goOn.SetResult();
        Assert.Equal(HttpStatusCode.NoContent, (await running).StatusCode);
        await Eventually.True(() => _inventory.Calls[^1].ToString() == $"DELETE {Internal(party)}", "the deletion");
    }

    // ---- Helpers

    private (string Key, string? Value)[] Settings =>
        [("Accounts:InventoryApiKey", Key), ("ReverseProxy:Clusters:inventory:Destinations:local:Address", _inventory.Address)];

    private static string Internal(string party) => $"/api/internal/parties/{party.Split('/')[^1]}";

    private static async Task Register(HttpClient member, string party, Guid list, bool feeds) =>
        Assert.True((await Put(member, party, list, new { kind = "list", name = "Weekly", access = "members", feedsInventory = feeds })).IsSuccessStatusCode);

    private string? Last(string party) =>
        _inventory.Calls.LastOrDefault(call => call.Method == "PUT" && call.Target == Internal(party) + "/intake-lists")?.Body;

    private int Attempts(string party) => _inventory.Calls.Count(call => call.Target.StartsWith(Internal(party)));

    /// <summary>The last thing InventoryService hears of the party's lists is this.</summary>
    private Task Told(string party, params Guid[] lists)
    {
        var expected = $$"""{"listIds":[{{string.Join(',', lists.Select(list => $"\"{list}\""))}}]}""";
        return Eventually.True(() => Last(party) == expected, expected);
    }
}
