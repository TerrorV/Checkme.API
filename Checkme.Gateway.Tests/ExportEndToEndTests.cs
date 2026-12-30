using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>CM-140: an export from the real Checkme.API and the real InventoryService, whose answers <see cref="ExportTests"/> only imitates.</summary>
public sealed class ExportEndToEndTests
{
    /// <summary>What Checkme.API tells a JPEG picture by: a frame of 1 x 1, a scan and data after it.</summary>
    private static readonly byte[] Jpeg =
    [
        0xFF, 0xD8,
        0xFF, 0xC0, 0, 11, 8, 0, 1, 0, 1, 1, 1, 0x11, 0,
        0xFF, 0xDA, 0, 8, 1, 1, 0, 0, 63, 0,
        .. Enumerable.Range(0, 5000).Select(n => (byte)(n * 7)),
    ];

    [InventoryServiceFact]
    public async Task Two_parties_take_away_what_is_theirs()
    {
        using var checkme = await CheckmeApiProcess.StartAsync();
        using var inventory = await InventoryServiceProcess.StartAsync(checkme.Address);
        using var host = new AccountsHost(
            ("Accounts:InventoryApiKey", InventoryServiceProcess.ApiKey),
            ("Accounts:Exports:KeepFreeBytes", "0"),
            ("ReverseProxy:Clusters:checkme:Destinations:local:Address", checkme.Address),
            ("ReverseProxy:Clusters:inventory:Destinations:local:Address", inventory.Address));
        host.UseKestrel();
        var (anna, mallory) = (await host.SignedIn("Anna"), await host.SignedIn("Mallory"));
        var (home, theirs) = (await CreateParty(anna), await CreateParty(mallory));
        var list = await Fill(anna, home, "Homely");
        var other = await Fill(mallory, theirs, "Theirs");

        var size = await (await anna.GetAsync($"{home}/export/size")).Json(HttpStatusCode.OK);
        await (await anna.PostAsync($"{home}/export", null)).Json(HttpStatusCode.Accepted);
        await Eventually.True(async () => await Status() != "running", "the export");
        Assert.Equal("ready", await Status());
        using var zip = await ExportTests.Download(anna, home);

        List<string> unused = [];

        // One call each of what the inventory has, and none of it empty.
        foreach (var name in new[] { "items", "movements", "prices", "places", "types", "recipes", "batches", "sales", "receipts", "consumption", "reorders", "intake" })
        {
            Assert.NotEmpty(ExportTests.Json(zip, $"inventory/{name}.json").EnumerateArray());
            var rows = ExportTests.Csv(zip, $"inventory/{name}.csv");
            Assert.True(rows.Length > 1, name);

            // Every column is the name of something, so none is empty in all rows but the ones for what did not happen here.
            var used = rows.Skip(1).Select(row => row.Split(',')).ToList();
            Assert.All(used, row => Assert.Equal(rows[0].Split(',').Length, row.Length));
            var empty = rows[0].Split(',').Where((_, column) => used.All(row => row[column].Length == 0));
            unused.AddRange(empty.Select(column => $"{name}: {column}"));
        }

        Assert.Equal(["batches: undoneAt", "sales: undoneAt", "consumption: decidedAt", "reorders: closedAt"], unused);

        Assert.Matches("^lists/00[12] Homely/001 Homely milk[.]jpg$", Assert.Single(zip.Entries.Select(e => e.FullName), name => name.EndsWith(".jpg")));
        Assert.Contains("Homely,Dairy,Homely milk,", ExportTests.Csv(zip, "stores.csv"));
        var all = ExportTests.AllText(zip);
        Assert.Contains("Homely flour", all);
        foreach (var secret in new[] { "Theirs", "Mallory", InventoryServiceProcess.ApiKey, $"{list}", $"{other}", theirs.Split('/')[^1] })
        {
            Assert.DoesNotContain(secret, all, StringComparison.OrdinalIgnoreCase);
        }

        var bytes = (await (await anna.GetAsync($"{home}/export")).Json(HttpStatusCode.OK)).GetProperty("bytes").GetInt64();
        Assert.InRange(size.GetProperty("bytes").GetInt64(), bytes * 0.95, bytes * 1.05);
        Assert.Equal((1, 1, 1), (size.GetProperty("lists").GetInt32(), size.GetProperty("stores").GetInt32(), size.GetProperty("pictures").GetInt32()));

        // It does not outlive its party, nor does the party's inventory come back because of it.
        await (await anna.PostAsync($"{home}/export", null)).Json(HttpStatusCode.Accepted);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(home)).StatusCode);
        await Eventually.True(() => !inventory.HasDatabase(home.Split('/')[^1]) && Directory.GetFiles(host.ExportFolder).Length == 1, "all of the party to go");
        await Task.Delay(500);
        Assert.False(inventory.HasDatabase(home.Split('/')[^1]));

        async Task<string?> Status() => (await (await anna.GetAsync($"{home}/export")).Json(HttpStatusCode.OK)).GetProperty("status").GetString();
    }

    /// <summary>Something of everything. Returns the ID of the list.</summary>
    private static async Task<Guid> Fill(HttpClient owner, string party, string word)
    {
        var (list, store, picture, milk) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await (await Put(owner, party, list, new { kind = "list", name = word, access = "members", feedsInventory = true })).Json(HttpStatusCode.Created);
        await (await Put(owner, party, store, new { kind = "store", name = word, access = "members" })).Json(HttpStatusCode.Created);
        await Post("/api/v2/lists", new { id = list });
        await Post("/api/v2/stores", new { id = store, name = word });
        Assert.Equal(HttpStatusCode.Created, (await owner.PutAsync($"/api/v2/lists/{list}/pictures/{picture}", new ByteArrayContent(Jpeg))).StatusCode);
        await Post($"/api/v2/lists/{list}/ops", new
        {
            ops = new object[]
            {
                new { opId = Guid.NewGuid(), type = "add", itemId = milk, name = $"{word} milk", quantity = 2, unit = "l", barcode = "4006381333931" },
                new { opId = Guid.NewGuid(), type = "setPicture", itemId = milk, picture },
                new { opId = Guid.NewGuid(), type = "setState", itemId = milk, state = "done" },
            },
        });
        var section = Guid.NewGuid();
        await Post($"/api/v2/stores/{store}/ops", new
        {
            ops = new object[]
            {
                new { opId = Guid.NewGuid(), type = "addSection", sectionId = section, name = "Dairy" },
                new { opId = Guid.NewGuid(), type = "place", name = $"{word} milk", sectionId = section },
            },
        });

        var stock = $"/parties/{party.Split('/')[^1]}/inventory/api";
        var place = (await Post($"{stock}/Locations", new { name = $"{word} cellar", description = "Cold" })).GetProperty("id").GetInt64();
        var type = (await Post($"{stock}/ItemTypes", new { name = $"{word} food", description = "Eaten" })).GetProperty("id").GetInt64();
        var flour = (await Post($"{stock}/Items", new { name = $"{word} flour", description = "White", expiresAt = "2027-03-01", amount = 5000, baseUnit = "g", typeId = type, reorderThreshold = 4900, reorderMode = "suggest" })).GetProperty("id").GetInt64();
        var bread = (await Post($"{stock}/Items", new { name = $"{word} bread", amount = 0, baseUnit = "pcs", sellingPrice = 3 })).GetProperty("id").GetInt64();
        Assert.True((await owner.PutAsJsonAsync($"{stock}/Items/{flour}/locations", new[] { place })).IsSuccessStatusCode);
        Assert.True((await owner.PutAsJsonAsync($"{stock}/Items/{flour}/barcodes/96385074", new { packQuantity = 1, packUnit = "kg" })).IsSuccessStatusCode);
        await Post($"{stock}/receipts", new
        {
            shop = $"{word} shop", day = "2026-12-20", currency = "EUR", total = 2.5,
            lines = new object[] { new { name = $"{word} flour", quantity = 1000, unit = "g", paid = 2.5, itemId = flour, listId = list, sourceItemId = milk } },
        });
        var recipe = (await Post($"{stock}/recipes", new
        {
            name = $"{word} loaf", servings = 1, otherCost = 0.1, lines = new[] { new { itemId = flour, quantity = 500, unit = "g" } },
            product = new { itemId = bread, quantity = 1, unit = "pcs", mode = "forStock" },
        })).GetProperty("id").GetInt64();
        await Post($"{stock}/batches", new { recipeId = recipe, good = 2, failed = 1, expiresOn = "2027-01-02", note = word });
        await Post($"{stock}/sales", new { items = new[] { new { itemId = bread, quantity = 1, unit = "pcs" } }, note = word });
        await Post($"{stock}/consumption/proposals", new { kind = "manual", note = word, lines = new[] { new { itemId = flour, quantity = 1, unit = "g" } } });
        await Eventually.True(async () => (await owner.GetStringAsync($"{stock}/intake")).Contains($"{word} milk"), "the milk");
        return list;

        async Task<JsonElement> Post(string address, object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", $"{Guid.NewGuid()}");
            using var response = await owner.SendAsync(request);
            Assert.True(response.IsSuccessStatusCode, $"{address}: {await response.Content.ReadAsStringAsync()}");
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }
}
