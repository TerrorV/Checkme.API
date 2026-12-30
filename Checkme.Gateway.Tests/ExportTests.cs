using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Checkme.Accounts;
using Microsoft.EntityFrameworkCore;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>
/// CM-140: "Your data" of docs/accounts-v1.md. Which role may do what is in <see cref="BusinessTests"/> too, the same against
/// the real services in <see cref="ExportEndToEndTests"/>.
/// </summary>
public sealed partial class ExportTests : IAsyncLifetime
{
    private const string Key = "the-key-of-the-inventory-service";
    private FakeService _checkme = null!;
    private FakeService _inventory = null!;
    private AccountsHost _host = null!;

    /// <summary>What the services have: by path in Checkme.API, by party and path in InventoryService.</summary>
    private readonly Dictionary<string, FakeService.Content> _data = [];

    public async Task InitializeAsync()
    {
        _checkme = await FakeService.StartAsync();
        _inventory = await FakeService.StartAsync();
        _checkme.Answer = call => Task.FromResult(_data.ContainsKey(call.Target) ? 200 : 404);
        _checkme.Body = call => _data[call.Target];
        _inventory.Answer = call => Task.FromResult(
            call.Target.StartsWith("/api/internal/") ? 204
            : _data.ContainsKey(OfParty(call)) || Empty(call) is not null ? 200
            : 404);
        _inventory.Body = call => _data.GetValueOrDefault(OfParty(call)) ?? Empty(call);
        _host = new AccountsHost(Settings());

        static string OfParty(FakeService.Call call) => $"{call.Headers.GetValueOrDefault("X-Party-Id")} {call.Target}";

        // A party without any inventory has empty lists, not none.
        static FakeService.Content? Empty(FakeService.Call call) =>
            call.Target.StartsWith("/api/receipts?") ? FakeService.Content.Json(new { receipts = Array.Empty<object>() })
            : call.Target.Split('/').Length == 3 || call.Target is "/api/consumption/proposals" or "/api/reorder/suggestions?includeClosed=true" ? FakeService.Content.Json(Array.Empty<object>())
            : null;
    }

    public async Task DisposeAsync()
    {
        _host.Dispose();
        await _checkme.DisposeAsync();
        await _inventory.DisposeAsync();
    }

    // ---- What is in it

    [Fact]
    public async Task An_owner_takes_away_everything_a_party_has()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        await Join(anna, await _host.SignedIn("Борис"), party);
        var (milk, bread) = (Picture(1, 3000), Picture(2, 5000));
        var (milkId, breadId) = (Guid.NewGuid(), Guid.NewGuid());
        var weekly = await List(anna, party, "Weekly / ../sho:p", [("Мляко", milkId, milk), ("=1+1", breadId, bread), ("Plain, \"quoted\"", null, null)]);
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        var store = await Store(anna, party, "Corner shop", "Dairy", "Мляко");
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        var ended = await List(anna, party, "Old secrets", [("Hidden", null, null)]);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{party}/documents/{ended}")).StatusCode);
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        var neverMade = Guid.NewGuid();
        await (await Put(anna, party, neverMade, new { kind = "list", name = "Never made", access = "link", feedsInventory = false })).Json(HttpStatusCode.Created);
        Stock(party, weekly);

        await Ready(anna, party);
        using var zip = await Download(anna, party);

        Assert.Equal(
            [
                "README.txt", "documents.json",
                .. new[] { "batches", "consumption", "intake", "items", "movements", "places", "prices", "receipts", "recipes", "reorders", "sales", "types" }
                    .SelectMany(name => new[] { $"inventory/{name}.csv", $"inventory/{name}.json" }),
                "lists.csv", "lists/001 Weekly _ ___sho_p.json", "lists/001 Weekly _ ___sho_p/001 Мляко.webp", "lists/001 Weekly _ ___sho_p/002 _1_1.jpg",
                "party.json", "stores.csv", "stores/002 Corner shop.json",
            ],
            zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        Assert.Equal(milk, Bytes(zip, "lists/001 Weekly _ ___sho_p/001 Мляко.webp"));
        Assert.Equal(bread, Bytes(zip, "lists/001 Weekly _ ___sho_p/002 _1_1.jpg"));

        var list = Json(zip, "lists/001 Weekly _ ___sho_p.json");
        Assert.Equal("Weekly / ../sho:p", list.GetProperty("name").GetString());
        Assert.Equal("lists/001 Weekly _ ___sho_p/001 Мляко.webp", list.GetProperty("items")[0].GetProperty("pictureFile").GetString());
        Assert.Equal(3, list.GetProperty("items").GetArrayLength());
        Assert.Equal(
            [
                "list,items.name,items.state,items.quantity,items.unit,items.barcode,items.pictureFile,items.updatedAt",
                "Weekly / ../sho:p,Мляко,done,1.5,l,04006381,lists/001 Weekly _ ___sho_p/001 Мляко.webp,2026-12-26T12:00:00Z",
                "Weekly / ../sho:p,'=1+1,done,1.5,l,04006381,lists/001 Weekly _ ___sho_p/002 _1_1.jpg,2026-12-26T12:00:00Z",
                "Weekly / ../sho:p,\"Plain, \"\"quoted\"\"\",done,1.5,l,04006381,,2026-12-26T12:00:00Z",
            ],
            Csv(zip, "lists.csv"));
        Assert.Equal(["store,placements.section,placements.name,placements.barcode", "Corner shop,Dairy,Мляко,"], Csv(zip, "stores.csv"));
        Assert.Equal(
            ["1 list Weekly / ../sho:p False lists/001 Weekly _ ___sho_p.json", "2 store Corner shop False stores/002 Corner shop.json", "3 list Old secrets True ", "4 list Never made False "],
            Json(zip, "documents.json").EnumerateArray().Select(d => string.Join(' ', new[] { "number", "kind", "name", "ended", "file" }.Select(name => d.GetProperty(name)))));
        Assert.Equal(["Anna owner", "Борис member"], Json(zip, "party.json").GetProperty("members").EnumerateArray().Select(m => $"{m.GetProperty("displayName")} {m.GetProperty("role")}").Order(StringComparer.Ordinal));

        // The inventory, with the names of items where there were only numbers.
        Assert.Equal(["id,itemId,itemName,delta,enteredQuantity,enteredUnit,amountAfter,reason,sourceRef,note,createdAt,memberId", "7,5,Flour,-1.25,,,,sale,,\"'-1 \nline\",,"], Csv(zip, "inventory/movements.csv"));
        Assert.Equal(["id,day,shop,currency,total,other,createdAt,memberId,lines.name,lines.quantity,lines.unit,lines.paid,lines.itemId", "3,2026-12-01,Billa,EUR,2.50,,,,Flour,1,kg,2.10,5", "3,2026-12-01,Billa,EUR,2.50,,,,Bag,,,0.40,"], Csv(zip, "inventory/receipts.csv"));
        Assert.Equal("2.50", Json(zip, "inventory/receipts.json")[0].GetProperty("total").GetRawText());
        Assert.Contains("5,Flour,2026-12-01,receipt,Billa,", Csv(zip, "inventory/prices.csv")[1]);
        Assert.Contains("Cellar; Kitchen", Csv(zip, "inventory/items.csv")[1]);
        Assert.Equal("[]", Text(zip, "inventory/sales.json").Trim());
        Assert.Single(Csv(zip, "inventory/sales.csv"));

        // Not in it.
        var all = AllText(zip);
        foreach (var secret in new[] { $"{weekly}", $"{store}", $"{ended}", $"{neverMade}", $"{milkId}", Key, "Hidden", "idempotencyKey", "listId" })
        {
            Assert.DoesNotContain(secret, all, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(_inventory.Calls, call => call.Target.Contains("recognition"));
        Assert.DoesNotContain(_checkme.Calls, call => call.Target.Contains($"{ended}"));
        Assert.All(_checkme.Calls, call => Assert.False(call.Headers.ContainsKey("X-Api-Key")));
        Assert.DoesNotContain(_host.Log.Entries, entry => entry.Contains("Exports") && new[] { $"{weekly}", Key, "Мляко" }.Any(entry.Contains));
    }

    [Fact]
    public async Task Nothing_of_another_party_is_in_it()
    {
        var anna = await _host.SignedIn("Anna");
        var (home, shop) = (await CreateParty(anna), await CreateParty(anna)); // even of the same owner
        var mallory = await _host.SignedIn("Mallory");
        var theirs = await CreateParty(mallory);
        foreach (var (owner, party, word) in new[] { (anna, home, "Homely"), (anna, shop, "Shoppy"), (mallory, theirs, "Theirs") })
        {
            await List(owner, party, word, [(word, Guid.NewGuid(), Picture(1, 100))]);
            await Store(owner, party, word, word, word);
            Stock(party, Guid.NewGuid(), word);
        }

        // All at once.
        foreach (var (owner, party) in new[] { (anna, home), (anna, shop), (mallory, theirs) })
        {
            await (await owner.PostAsync($"{party}/export", null)).Json(HttpStatusCode.Accepted);
        }

        foreach (var (owner, party, own) in new[] { (anna, home, "Homely"), (anna, shop, "Shoppy"), (mallory, theirs, "Theirs") })
        {
            await IsReady(owner, party);
            using var zip = await Download(owner, party);
            var all = AllText(zip);
            Assert.Equal([own], new[] { "Homely", "Shoppy", "Theirs" }.Where(all.Contains));
            Assert.Equal(owner == anna ? ["Anna"] : ["Mallory"], new[] { "Anna", "Mallory" }.Where(all.Contains));
        }

        // Nor can it be had by asking for the other's.
        await (await mallory.GetAsync($"{home}/export/file")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await _host.Browser().GetAsync($"{home}/export/file")).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
    }

    [Fact]
    public async Task Without_an_inventory_there_are_lists_and_stores_only()
    {
        using var host = new AccountsHost(Settings(("Accounts:InventoryApiKey", null)));
        var anna = await host.SignedIn("Anna");
        var party = await CreateParty(anna);
        await List(anna, party, "Weekly", []);

        await Ready(anna, party);

        using var zip = await Download(anna, party);
        Assert.Equal(["README.txt", "documents.json", "lists.csv", "lists/001 Weekly.json", "party.json", "stores.csv"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        Assert.Empty(_inventory.Calls);
    }

    [Fact]
    public async Task Receipts_of_many_pages_are_all_in_it_once()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var id = party.Split('/')[^1];
        // One saved while the pages are read: the last of the first page is the first of the second again.
        Page(1, Enumerable.Range(0, 100).Select(n => 1000 - n));
        Page(2, Enumerable.Range(0, 100).Select(n => 901 - n));
        Page(3, [801, 800]);
        foreach (var receipt in Enumerable.Range(800, 201))
        {
            _data[$"{id} /api/receipts/{receipt}"] = FakeService.Content.Json(new { id = receipt, shop = "Billa", lines = new[] { new { name = "Milk" } } });
        }

        await Ready(anna, party);

        using var zip = await Download(anna, party);
        Assert.Equal(Enumerable.Range(800, 201), Json(zip, "inventory/receipts.json").EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).Order());

        void Page(int page, IEnumerable<int> receipts) =>
            _data[$"{id} /api/receipts?page={page}&pageSize=100"] = FakeService.Content.Json(new { receipts = receipts.Select(receipt => new { id = receipt }) });
    }

    // ---- Who

    [Fact]
    public async Task Only_owners_have_it_as_long_as_they_are_owners()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna, "business");
        var (boris, vera, stefan) = (await _host.SignedIn("Boris"), await _host.SignedIn("Vera"), await _host.SignedIn("Stefan"));
        await Join(anna, boris, party);
        await Join(anna, vera, party);
        await Join(anna, stefan, party, "staff");
        var borisId = (await (await boris.GetAsync("/accounts/v1/me")).Json(HttpStatusCode.OK)).GetProperty("id");
        await (await anna.PatchAsJsonAsync($"{party}/members/{borisId}", new { role = "owner" })).Json(HttpStatusCode.OK);
        await Ready(anna, party);

        // The other owner has the same one.
        using (var zip = await Download(boris, party))
        {
            Assert.NotEmpty(zip.Entries);
        }

        foreach (var browser in new[] { vera, stefan })
        {
            await (await browser.GetAsync($"{party}/export")).IsProblem(HttpStatusCode.Forbidden, "owner_only");
            await (await browser.GetAsync($"{party}/export/file")).IsProblem(HttpStatusCode.Forbidden, "owner_only");
        }

        await (await anna.PatchAsJsonAsync($"{party}/members/{borisId}", new { role = "member" })).Json(HttpStatusCode.OK);
        await (await boris.GetAsync($"{party}/export/file")).IsProblem(HttpStatusCode.Forbidden, "owner_only");
        await anna.DeleteAsync($"{party}/members/{borisId}");
        await (await boris.GetAsync($"{party}/export/file")).IsProblem(HttpStatusCode.NotFound, "not_found");
        (await Download(anna, party)).Dispose();
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("DELETE")]
    public async Task Another_site_can_neither_start_nor_delete_one(string method)
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        await Ready(anna, party);
        var before = await anna.GetStringAsync($"{party}/export");
        anna.DefaultRequestHeaders.Remove("Origin");
        anna.DefaultRequestHeaders.Add("Origin", "http://evil.example");

        await (await anna.SendAsync(new HttpRequestMessage(new HttpMethod(method), $"{party}/export"))).IsProblem(HttpStatusCode.Forbidden, "bad_origin");

        Assert.Equal(before, await anna.GetStringAsync($"{party}/export"));
    }

    // ---- One at a time, and for how long

    [Fact]
    public async Task While_one_is_being_made_no_other_begins()
    {
        var release = Hold(_checkme);
        var anna = await _host.SignedIn("Anna");
        var (first, second) = (await CreateParty(anna), await CreateParty(anna));
        var (list, later) = (await List(anna, first, "Weekly", []), await List(anna, second, "Later", []));

        var begun = await (await anna.PostAsync($"{first}/export", null)).Json(HttpStatusCode.Accepted);
        Assert.Equal(["id", "startedAt", "status"], begun.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("running", begun.GetProperty("status").GetString());
        await Eventually.True(() => _checkme.Calls.Any(call => call.Target.Contains($"{list}")), "the first one to begin");
        _host.Clock.Advance(TimeSpan.FromSeconds(1));
        await (await anna.PostAsync($"{second}/export", null)).Json(HttpStatusCode.Accepted);

        // Asked again it is the same one.
        Assert.Equal(begun.GetRawText(), (await (await anna.PostAsync($"{first}/export", null)).Json(HttpStatusCode.Accepted)).GetRawText());
        await (await anna.GetAsync($"{first}/export/file")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await Task.Delay(300);
        Assert.DoesNotContain(_checkme.Calls, call => call.Target.Contains($"{later}"));
        Assert.Single(_checkme.Calls, call => call.Target.Contains($"{list}"));

        release();
        var ready = await IsReady(anna, first);
        Assert.Equal(begun.GetProperty("id").GetGuid(), ready.GetProperty("id").GetGuid());
        Assert.Equal(["bytes", "expiresAt", "finishedAt", "id", "startedAt", "status"], ready.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(TimeSpan.FromHours(24), ready.GetProperty("expiresAt").GetDateTimeOffset() - ready.GetProperty("finishedAt").GetDateTimeOffset());
        await IsReady(anna, second);

        // A new one takes the place of the finished one.
        var again = await Ready(anna, first);
        Assert.NotEqual(begun.GetProperty("id").GetGuid(), again.GetProperty("id").GetGuid());
        await Eventually.True(() => Files().Length == 2 && Files().Contains($"{again.GetProperty("id")}.zip"), "the first file to go");
    }

    [Fact]
    public async Task It_is_gone_after_24_hours_with_its_file()
    {
        var anna = await _host.SignedIn("Anna");
        var (party, other) = (await CreateParty(anna), await CreateParty(anna));
        await Ready(anna, party);
        var file = Assert.Single(Files());

        _host.Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        (await Download(anna, party)).Dispose();
        _host.Clock.Advance(TimeSpan.FromSeconds(1));
        await (await anna.GetAsync($"{party}/export")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await anna.GetAsync($"{party}/export/file")).IsProblem(HttpStatusCode.NotFound, "not_found");

        // The gateway looks once a minute; something else to do wakes it earlier.
        await Ready(anna, other);
        await Eventually.True(() => !Files().Contains(file), "the file to go");
        Assert.Equal(1, await _host.WithDatabase(db => db.Exports.CountAsync()));
    }

    [Theory]
    [InlineData("export")]
    [InlineData("party")]
    [InlineData("account")]
    public async Task A_finished_one_goes_with_its_party(string deleted)
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        await Ready(anna, party);
        Assert.Single(Files());

        for (var repeat = 0; repeat < (deleted == "export" ? 2 : 1); repeat++)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Address(deleted, party))).StatusCode);
        }

        await Eventually.True(() => Files().Length == 0, "the file to go");
        Assert.Equal(0, await _host.WithDatabase(db => db.Exports.CountAsync()));
    }

    [Theory]
    [InlineData("export")]
    [InlineData("party")]
    [InlineData("account")]
    public async Task One_that_is_being_made_stops_with_its_party(string deleted)
    {
        var release = Hold(_inventory, "/api/Items");
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        await (await anna.PostAsync($"{party}/export", null)).Json(HttpStatusCode.Accepted);
        await Eventually.True(() => _inventory.Calls.Any(call => call.Target == "/api/Items"), "the inventory to be read");
        Assert.Contains(Files(), file => file.EndsWith(".part"));

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Address(deleted, party))).StatusCode);

        // At once, although InventoryService never answered.
        await Eventually.True(() => Files().Length == 0, "the files to go");
        if (deleted != "export")
        {
            // Nothing is asked after the deletion: that would begin a new inventory for a party that is gone.
            await Eventually.True(() => _inventory.Calls.Any(call => call.Method == "DELETE"), "the inventory's deletion");
            Assert.Equal("DELETE", _inventory.Calls[^1].Method);
        }

        release();
        Assert.DoesNotContain(_host.Log.Entries, entry => entry.StartsWith("Warning") && entry.Contains("Exports"));

        // The next one is made.
        var next = await _host.SignedIn("Boris");
        await Ready(next, await CreateParty(next));
    }

    [Fact]
    public async Task One_that_a_restart_interrupted_is_begun_again()
    {
        var release = Hold(_checkme);
        var first = new AccountsHost(Settings());
        try
        {
            var anna = await first.SignedIn("Anna");
            var party = await CreateParty(anna);
            await List(anna, party, "Weekly", [("Milk", Guid.NewGuid(), Picture(1, 1000))]);
            var id = (await (await anna.PostAsync($"{party}/export", null)).Json(HttpStatusCode.Accepted)).GetProperty("id").GetGuid();
            await Eventually.True(() => _checkme.Calls.Count > 0, "the export to begin");
            await first.StopAsync();
            Assert.Contains(Files(first), file => file == $"{id}.part");
            release();

            await using var second = first.Create(Settings());
            var again = first.Browser(gateway: second);
            await AccountsHost.SignIn(again, "Anna");
            Assert.Equal(id, (await IsReady(again, party)).GetProperty("id").GetGuid());
            using var zip = await Download(again, party);
            Assert.Contains(zip.Entries, entry => entry.FullName == "lists/001 Weekly/001 Milk.webp");
            Assert.Equal([$"{id}.zip"], Files(first));
        }
        finally
        {
            first.Dispose();
        }
    }

    // ---- When something is wrong

    [Fact]
    public async Task When_a_service_is_away_it_fails_and_can_be_started_again()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        await List(anna, party, "Weekly", []);
        var answer = _checkme.Answer;
        _checkme.Answer = _ => Task.FromResult(500);

        await (await anna.PostAsync($"{party}/export", null)).Json(HttpStatusCode.Accepted);
        await Eventually.True(async () => await Status(anna, party) == "failed", "it to fail");

        Assert.Equal(4, _checkme.Calls.Count);
        await (await anna.GetAsync($"{party}/export/file")).IsProblem(HttpStatusCode.NotFound, "not_found");
        Assert.Empty(Files());
        Assert.Contains(_host.Log.Entries, entry => entry.StartsWith("Warning") && entry.Contains("Checkme.API answered 500"));

        _checkme.Answer = answer;
        await Ready(anna, party);
        (await Download(anna, party)).Dispose();
    }

    [Fact]
    public async Task Told_to_wait_it_waits()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        await List(anna, party, "Weekly", []);
        var answer = _checkme.Answer;
        _checkme.RetryAfter = 2;
        _checkme.Answer = call => _checkme.Calls.Count == 1 ? Task.FromResult(429) : answer(call);

        var begin = DateTime.UtcNow;
        await Ready(anna, party);

        Assert.InRange(DateTime.UtcNow - begin, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(30));
        // As nobody's address, so that it uses up nobody's calls.
        Assert.All(_checkme.Calls, call => Assert.Equal("192.0.2.1", call.Headers["X-Forwarded-For"]));
    }

    [Fact]
    public async Task On_a_disk_that_is_nearly_full_none_is_made()
    {
        using var host = new AccountsHost(Settings(("Accounts:Exports:KeepFreeBytes", $"{long.MaxValue}")));
        var anna = await host.SignedIn("Anna");
        var party = await CreateParty(anna);

        await (await anna.PostAsync($"{party}/export", null)).Json(HttpStatusCode.Accepted);
        await Eventually.True(async () => await Status(anna, party) == "failed", "it to fail");

        Assert.Empty(Files(host));
        Assert.Contains(host.Log.Entries, entry => entry.StartsWith("Warning") && entry.Contains("KeepFreeBytes"));
    }

    // ---- The size

    [Fact]
    public async Task It_says_how_large_it_gets_before_it_starts()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        for (var list = 1; list <= 2; list++)
        {
            await List(anna, party, $"List {list}", [.. Enumerable.Range(1, 9).Select(n => ($"Item {n}", (Guid?)Guid.NewGuid(), Picture(n, 10_000 * n)))]);
        }

        await Store(anna, party, "Shop", "Dairy", "Milk");
        Stock(party, Guid.NewGuid());
        anna.DefaultRequestHeaders.Add(AccountsHost.AddressHeader, "203.0.113.7");

        var size = await Size(anna, party);

        await (await anna.GetAsync($"{party}/export")).IsProblem(HttpStatusCode.NotFound, "not_found"); // nothing has begun
        Assert.Empty(Files());
        Assert.All(_checkme.Calls, call => Assert.Equal("203.0.113.7", call.Headers["X-Forwarded-For"]));
        Assert.Equal((2, 1, 18), (size.Lists, size.Stores, size.Pictures));
        var made = (await Ready(anna, party)).GetProperty("bytes").GetInt64();
        Assert.InRange(size.Bytes, made * 0.98, made * 1.02);
    }

    [Fact]
    public async Task The_size_of_a_large_party_is_an_estimate_from_a_part_of_it()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        for (var list = 1; list <= 60; list++)
        {
            await List(anna, party, $"List {list}", [("Milk", Guid.NewGuid(), Picture(list, 20_000)), ("Bread", Guid.NewGuid(), Picture(list, 20_000))]);
        }

        var size = await Size(anna, party);

        Assert.Equal(50 + 20, _checkme.Calls.Count);
        Assert.Equal((60, 0, 120), (size.Lists, size.Stores, size.Pictures));
        var made = (await Ready(anna, party)).GetProperty("bytes").GetInt64();
        Assert.InRange(size.Bytes, made * 0.9, made * 1.1);
    }

    [Fact]
    public async Task Without_an_answer_of_the_services_there_is_no_size()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        await List(anna, party, "Weekly", []);
        _checkme.RetryAfter = 17;
        _checkme.Answer = _ => Task.FromResult(429);

        using var response = await anna.GetAsync($"{party}/export/size");

        await response.IsProblem(HttpStatusCode.ServiceUnavailable, "export_unavailable");
        Assert.Equal(TimeSpan.FromSeconds(17), response.Headers.RetryAfter?.Delta);
        Assert.Single(_checkme.Calls);
    }

    // ---- The file

    [Fact]
    public async Task Pictures_go_to_the_disk_one_by_one_and_are_never_all_in_memory()
    {
        const int Pictures = 200;
        const int PictureBytes = 1024 * 1024;
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var picture = Picture(1, PictureBytes);
        for (var list = 0; list < 4; list++)
        {
            await List(anna, party, $"List {list}", [.. Enumerable.Range(1, Pictures / 4).Select(n => ($"Item {n}", (Guid?)Guid.NewGuid(), picture))]);
        }

        // Whenever a picture is asked for, all before it are in the file already.
        var (asked, missing, atOnce) = (0, new List<string>(), 0);
        var answer = _checkme.Answer;
        _checkme.Answer = async call =>
        {
            if (!call.Target.Contains("/pictures/"))
            {
                return await answer(call);
            }

            var now = Interlocked.Increment(ref atOnce);
            var before = asked++;
            var written = new DirectoryInfo(_host.ExportFolder).GetFiles("*.part").Single().Length;
            if (now > 1 || written < (long)(before - 1) * PictureBytes)
            {
                missing.Add($"{before} pictures asked for, {now} at once, {written} bytes written");
            }

            Interlocked.Decrement(ref atOnce);
            return await answer(call);
        };

        var made = await Ready(anna, party);

        Assert.Empty(missing);
        Assert.Equal(Pictures, asked);
        Assert.InRange(made.GetProperty("bytes").GetInt64(), (long)Pictures * PictureBytes, (long)Pictures * PictureBytes * 101 / 100);
        using var zip = await Download(anna, party);
        Assert.Equal(Pictures, zip.Entries.Count(entry => entry.FullName.EndsWith(".webp") && entry.Length == PictureBytes));
    }

    [Fact]
    public async Task The_file_is_a_private_download_that_can_be_taken_in_parts()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        await Ready(anna, party);

        using var whole = await anna.GetAsync($"{party}/export/file");
        var bytes = await whole.Content.ReadAsByteArrayAsync();
        Assert.Equal("application/zip", whole.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment; filename=export-2026-12-26.zip; filename*=UTF-8''export-2026-12-26.zip", whole.Content.Headers.ContentDisposition?.ToString());
        Assert.Equal("no-store", whole.Headers.CacheControl?.ToString());

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{party}/export/file") { Headers = { Range = new RangeHeaderValue(10, null) } };
        using var part = await anna.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(bytes[10..], await part.Content.ReadAsByteArrayAsync());

        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode Others = (UnixFileMode)0b111_111;
            Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(_host.ExportFolder) & Others);
            foreach (var file in Directory.GetFiles(_host.ExportFolder))
            {
                Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(file) & Others);
            }
        }
    }

    // ---- A person's own record

    [Fact]
    public async Task Everybody_can_have_what_is_kept_of_them()
    {
        using var host = new AccountsHost(Settings(("Accounts:Limits:NewPartiesPerDay", "5")));
        var anna = await host.SignedIn("Anna");
        var boris = await host.SignedIn("Борис");
        var party = await CreateParty(anna);
        await CreateParty(boris);
        await Join(anna, boris, party);
        var partyId = Guid.Parse(party.Split('/')[^1]);
        await host.WithDatabase(async db =>
        {
            db.FreePhotos.Add(new FreePhotosRow { Person = (await db.NewParties.FirstAsync(p => p.PartyId == partyId)).Person, Month = 2026 * 12 + 12, PartyId = Guid.Empty });
            return await db.SaveChangesAsync();
        });

        using var response = await anna.GetAsync("/accounts/v1/me/record");
        Assert.Equal("attachment; filename=my-account-2026-12-26.json; filename*=UTF-8''my-account-2026-12-26.json", response.Content.Headers.ContentDisposition?.ToString());
        var record = await response.Json(HttpStatusCode.OK);

        Assert.Equal(("test", "Anna", "Anna"), (record.GetProperty("provider").GetString(), record.GetProperty("subject").GetString(), record.GetProperty("displayName").GetString()));
        Assert.Single(record.GetProperty("sessions").EnumerateArray());
        var mine = Assert.Single(record.GetProperty("parties").EnumerateArray());
        Assert.Equal(("Home", "owner"), (mine.GetProperty("name").GetString(), mine.GetProperty("role").GetString()));
        Assert.Equal(["expiresAt", "id", "partyId", "role", "usesLeft"], Assert.Single(record.GetProperty("invitations").EnumerateArray()).EnumerateObject().Select(p => p.Name).Order());
        Assert.Single(record.GetProperty("remembered").GetProperty("newParties").EnumerateArray());
        Assert.Equal("2026-12", Assert.Single(record.GetProperty("remembered").GetProperty("freePhotos").EnumerateArray()).GetProperty("month").GetString());

        // No token, no hash of one, and nothing of anybody else.
        foreach (var hash in await host.WithDatabase(db => db.Sessions.Select(s => s.TokenHash).Concat(db.Invitations.Select(i => i.TokenHash)).ToListAsync()))
        {
            Assert.DoesNotContain(hash, record.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("Борис", record.GetRawText());
        var other = await (await boris.GetAsync("/accounts/v1/me/record")).Json(HttpStatusCode.OK);
        Assert.Equal(["member", "owner"], other.GetProperty("parties").EnumerateArray().Select(p => p.GetProperty("role").GetString()).Order());
        Assert.Empty(other.GetProperty("invitations").EnumerateArray());
    }

    // ---- Helpers

    private (string, string?)[] Settings(params (string, string?)[] others) =>
    [
        ("Accounts:InventoryApiKey", Key),
        ("Accounts:Exports:KeepFreeBytes", "0"),
        ("ReverseProxy:Clusters:checkme:Destinations:local:Address", _checkme.Address),
        ("ReverseProxy:Clusters:inventory:Destinations:local:Address", _inventory.Address),
        .. others,
    ];

    /// <summary>Holds up the answers to these calls until the result is called.</summary>
    private static Action Hold(FakeService service, string? target = null)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = service.Answer;
        service.Answer = async call =>
        {
            if (target is null || call.Target == target)
            {
                await gate.Task;
            }

            return await answer(call);
        };
        return gate.SetResult;
    }

    private static string Address(string what, string party) => what switch { "export" => $"{party}/export", "party" => party, _ => "/accounts/v1/me" };

    /// <summary>What is there of exports, without the lock.</summary>
    private string[] Files(AccountsHost? host = null) =>
        [.. new DirectoryInfo((host ?? _host).ExportFolder).GetFiles().Select(file => file.Name).Where(name => name != "lock")];

    /// <summary>Something no compression makes smaller.</summary>
    private static byte[] Picture(int number, int size)
    {
        var bytes = new byte[size];
        new Random(number).NextBytes(bytes);
        return bytes;
    }

    private async Task<Guid> List(HttpClient owner, string party, string name, (string Name, Guid? Picture, byte[]? Content)[] items)
    {
        var id = Guid.NewGuid();
        await (await Put(owner, party, id, new { kind = "list", name, access = "link", feedsInventory = false })).Json(HttpStatusCode.Created);
        _data[$"/api/v2/lists/{id}"] = FakeService.Content.Json(new
        {
            id,
            version = 3,
            items = items.Select(item => new Dictionary<string, object>
            {
                ["id"] = Guid.NewGuid(), ["name"] = item.Name, ["state"] = "done", ["quantity"] = 1.5, ["unit"] = "l", ["barcode"] = "04006381", ["updatedAt"] = "2026-12-26T12:00:00Z",
            }.Concat(item.Picture is { } picture ? [new("picture", picture)] : Array.Empty<KeyValuePair<string, object>>()).ToDictionary()),
        });
        foreach (var (_, picture, content) in items.Where(item => item.Picture is not null))
        {
            _data[$"/api/v2/lists/{id}/pictures/{picture}"] = new(name.StartsWith("Weekly /") && content!.Length == 5000 ? "image/jpeg" : "image/webp", content!);
        }

        return id;
    }

    private async Task<Guid> Store(HttpClient owner, string party, string name, string section, string placement)
    {
        var (id, sectionId) = (Guid.NewGuid(), Guid.NewGuid());
        await (await Put(owner, party, id, new { kind = "store", name, access = "members" })).Json(HttpStatusCode.Created);
        _data[$"/api/v2/stores/{id}"] = FakeService.Content.Json(new { id, version = 1, name, sections = new[] { new { id = sectionId, name = section } }, placements = new[] { new { name = placement, sectionId } } });
        return id;
    }

    /// <summary>Some of everything in the party's inventory.</summary>
    private void Stock(string party, Guid listId, string name = "Flour")
    {
        var id = party.Split('/')[^1];
        Add("Items", """[{"id":5,"name":"NAME","amount":2.75,"locations":[{"id":1,"name":"Cellar"},{"id":2,"name":"Kitchen"}]}]""");
        Add("Items/5/movements", """[{"id":7,"itemId":5,"delta":-1.25,"reason":"sale","note":"-1 \nline","idempotencyKey":"k"}]""");
        Add("Items/5/prices", """{"itemId":5,"prices":[{"source":"receipt","day":"2026-12-01","shop":"Billa","name":"NAME","paid":2.10}]}""");
        Add("receipts?page=1&pageSize=100", """{"receipts":[{"id":3}],"page":1,"pageSize":100,"count":1}""");
        Add("receipts/3", """{"id":3,"day":"2026-12-01","shop":"Billa","currency":"EUR","total":2.50,"lines":[{"id":1,"name":"NAME","quantity":1,"unit":"kg","paid":2.10,"itemId":5,"listId":"LIST"},{"id":2,"name":"Bag","paid":0.40}]}""");
        Add("intake", """[{"id":1,"listId":"LIST","name":"NAME","status":"pending"}]""");

        void Add(string path, string json) =>
            _data[$"{id} /api/{path}"] = new("application/json", Encoding.UTF8.GetBytes(json.Replace("NAME", name).Replace("LIST", $"{listId}")));
    }

    private static async Task<JsonElement> Ready(HttpClient owner, string party)
    {
        await (await owner.PostAsync($"{party}/export", null)).Json(HttpStatusCode.Accepted);
        return await IsReady(owner, party);
    }

    private static async Task<JsonElement> IsReady(HttpClient owner, string party)
    {
        await Eventually.True(async () => await Status(owner, party) != "running", "the export");
        var export = await (await owner.GetAsync($"{party}/export")).Json(HttpStatusCode.OK);
        Assert.Equal("ready", export.GetProperty("status").GetString());
        return export;
    }

    private static async Task<string?> Status(HttpClient owner, string party) =>
        (await (await owner.GetAsync($"{party}/export")).Json(HttpStatusCode.OK)).GetProperty("status").GetString();

    private static async Task<(int Lists, int Stores, int Pictures, long Bytes)> Size(HttpClient owner, string party)
    {
        var size = await (await owner.GetAsync($"{party}/export/size")).Json(HttpStatusCode.OK);
        return (size.GetProperty("lists").GetInt32(), size.GetProperty("stores").GetInt32(), size.GetProperty("pictures").GetInt32(), size.GetProperty("bytes").GetInt64());
    }

    internal static async Task<ZipArchive> Download(HttpClient owner, string party)
    {
        using var response = await owner.GetAsync($"{party}/export/file");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
    }

    private static byte[] Bytes(ZipArchive zip, string name)
    {
        using var content = new MemoryStream();
        using var entry = zip.GetEntry(name)!.Open();
        entry.CopyTo(content);
        return content.ToArray();
    }

    internal static string Text(ZipArchive zip, string name) => Encoding.UTF8.GetString(Bytes(zip, name));

    internal static JsonElement Json(ZipArchive zip, string name) => JsonSerializer.Deserialize<JsonElement>(Text(zip, name));

    /// <summary>The rows; the file begins with a byte order mark and ends each row with CR LF.</summary>
    internal static string[] Csv(ZipArchive zip, string name)
    {
        var text = Text(zip, name);
        Assert.StartsWith("﻿", text, StringComparison.Ordinal);
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        return text[1..^2].Split("\r\n");
    }

    /// <summary>Every name and every text in the file, one after the other.</summary>
    internal static string AllText(ZipArchive zip) => string.Join('\n', zip.Entries.Select(entry =>
        entry.FullName + "\n" + (PictureName().IsMatch(entry.FullName) ? "" : Text(zip, entry.FullName))));

    [GeneratedRegex(@"\.(jpg|webp)\z")]
    private static partial Regex PictureName();
}
