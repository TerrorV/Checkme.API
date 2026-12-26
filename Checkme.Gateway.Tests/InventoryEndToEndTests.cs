using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>CM-094: the gateway in front of the real Checkme.API and the real InventoryService.</summary>
public sealed class InventoryEndToEndTests
{
    [InventoryServiceFact]
    public async Task Two_parties_have_separate_stock_lists_and_ends()
    {
        using var checkme = await CheckmeApiProcess.StartAsync();
        using var inventory = await InventoryServiceProcess.StartAsync(checkme.Address);
        using var host = new AccountsHost(
            ("Accounts:InventoryApiKey", InventoryServiceProcess.ApiKey),
            ("ReverseProxy:Clusters:checkme:Destinations:local:Address", checkme.Address),
            ("ReverseProxy:Clusters:inventory:Destinations:local:Address", inventory.Address));
        host.UseKestrel();
        var anna = await host.SignedIn("Anna");
        var boris = await host.SignedIn("Boris");
        var mallory = await host.SignedIn("Mallory");
        var (home, theirs) = (await CreateParty(anna), await CreateParty(mallory));
        await Join(anna, boris, home);
        var (homeStock, theirStock) = (Inventory(home), Inventory(theirs));

        // The same item in both, and different stock.
        var item = await CreateItem(anna, homeStock, "Milk", 2);
        await CreateItem(mallory, theirStock, "Milk", 7);
        using var movement = new HttpRequestMessage(HttpMethod.Post, $"{homeStock}/api/Items/{item}/movements") { Content = JsonContent.Create(new { quantity = -1, reason = "consumption" }) };
        movement.Headers.Add("Idempotency-Key", "breakfast");
        await (await boris.SendAsync(movement)).Json(HttpStatusCode.OK);
        Assert.Equal("Milk 1", await Stock(anna, homeStock));
        Assert.Equal("Milk 1", await Stock(boris, homeStock));
        Assert.Equal("Milk 7", await Stock(mallory, theirStock));

        // Who did it is the one signed in.
        var borisId = (await (await boris.GetAsync("/accounts/v1/me")).Json(HttpStatusCode.OK)).GetProperty("id").GetString();
        var movements = await (await anna.GetAsync($"{homeStock}/api/Items/{item}/movements")).Json(HttpStatusCode.OK);
        Assert.Equal(borisId, movements.EnumerateArray().Last().GetProperty("memberId").GetString());

        // Neither asking for the other's stock nor claiming to be there helps.
        await (await mallory.GetAsync($"{homeStock}/api/Items")).IsProblem(HttpStatusCode.NotFound, "not_found");
        mallory.DefaultRequestHeaders.Add("X-Party-Id", home.Split('/')[^1]);
        mallory.DefaultRequestHeaders.Add("X-Api-Key", InventoryServiceProcess.ApiKey);
        Assert.Equal("Milk 7", await Stock(mallory, theirStock));
        await (await mallory.DeleteAsync($"{theirStock}/api/internal/parties/{home.Split('/')[^1]}")).IsProblem(HttpStatusCode.NotFound, "not_found");
        Assert.Equal(HttpStatusCode.NotFound, (await mallory.GetAsync("/inventory/api/Items")).StatusCode);

        // A ticked item of a list that feeds the inventory arrives at its party only.
        var (feeding, silent) = (await CreateList(anna, home, feeds: true), await CreateList(mallory, theirs, feeds: false));
        await Buy(anna, feeding, "Bread");
        await Buy(mallory, silent, "Wine");
        await Eventually.True(async () => await Intake(anna, homeStock) == "Bread", "the bread");
        Assert.Equal("", await Intake(mallory, theirStock));

        // Switched off, it stops; the other one, switched on, begins.
        await RegisterList(anna, home, feeding, feeds: false);
        await RegisterList(mallory, theirs, silent, feeds: true);
        await Buy(anna, feeding, "Butter");
        await Buy(mallory, silent, "Cheese");
        await Eventually.True(async () => (await Intake(mallory, theirStock)).Contains("Cheese"), "the cheese");
        Assert.Equal("Bread", await Intake(anna, homeStock));

        // One party goes with its stock, the other keeps its own.
        Assert.True(inventory.HasDatabase(home.Split('/')[^1]));
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(home)).StatusCode);
        await Eventually.True(() => !inventory.HasDatabase(home.Split('/')[^1]), "the party's database to go");
        await (await boris.GetAsync($"{homeStock}/api/Items")).IsProblem(HttpStatusCode.NotFound, "not_found");
        Assert.Equal("Milk 7", await Stock(mallory, theirStock));
        Assert.Equal(HttpStatusCode.NoContent, (await mallory.DeleteAsync("/accounts/v1/me")).StatusCode);
        await Eventually.True(() => !inventory.HasDatabase(theirs.Split('/')[^1]), "the other database to go with its last member");
    }

    private static string Inventory(string party) => $"/parties/{party.Split('/')[^1]}/inventory";

    private static async Task<long> CreateItem(HttpClient member, string stock, string name, int amount) =>
        (await (await member.PostAsJsonAsync($"{stock}/api/Items", new { name, amount })).Json(HttpStatusCode.Created)).GetProperty("id").GetInt64();

    private static async Task<string> Stock(HttpClient member, string stock) => Text(
        await (await member.GetAsync($"{stock}/api/Items")).Json(HttpStatusCode.OK),
        item => $"{item.GetProperty("name")} {item.GetProperty("amount").GetDecimal():0.###}");

    private static async Task<string> Intake(HttpClient member, string stock) => Text(
        await (await member.GetAsync($"{stock}/api/intake")).Json(HttpStatusCode.OK), entry => $"{entry.GetProperty("name")}");

    private static string Text(JsonElement array, Func<JsonElement, string> text) => string.Join(", ", array.EnumerateArray().Select(text));

    private static async Task<Guid> CreateList(HttpClient member, string party, bool feeds)
    {
        var id = Guid.NewGuid();
        await RegisterList(member, party, id, feeds);
        await (await member.PostAsJsonAsync("/api/v2/lists", new { id })).Json(HttpStatusCode.Created);
        return id;
    }

    private static async Task RegisterList(HttpClient member, string party, Guid id, bool feeds) =>
        Assert.True((await Put(member, party, id, new { kind = "list", name = "Weekly", access = "members", feedsInventory = feeds })).IsSuccessStatusCode);

    /// <summary>Adds an item to the list and ticks it.</summary>
    private static async Task Buy(HttpClient member, Guid list, string name)
    {
        var itemId = Guid.NewGuid();
        await (await member.PostAsJsonAsync($"/api/v2/lists/{list}/ops", new
        {
            ops = new object[]
            {
                new { opId = Guid.NewGuid(), type = "add", itemId, name },
                new { opId = Guid.NewGuid(), type = "setState", itemId, state = "done" },
            },
        })).Json(HttpStatusCode.OK);
    }
}
