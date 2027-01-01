using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Checkme.API.Tests;

/// <summary>The store endpoints against the in-memory host: every status code of stores-v2.md.</summary>
public sealed class StoreEndpointsTests(CheckmeApiFactory factory) : IClassFixture<CheckmeApiFactory>
{
    private const string Barcode = "3800000000017";

    private readonly HttpClient _client = factory.CreateClient();

    // ---- POST /api/v2/stores ----

    [Fact]
    public async Task Create_returns_201_with_an_empty_store_at_version_0()
    {
        var id = Guid.NewGuid();

        using var response = await _client.PostAsJsonAsync("/api/v2/stores", new { id, name = "  Пазар  " });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"/api/v2/stores/{id}", response.Headers.Location?.OriginalString);
        var body = await ReadJson(response);
        Assert.Equal(["id", "version", "name", "sections", "placements"], body.EnumerateObject().Select(p => p.Name));
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal(0, body.GetProperty("version").GetInt32());
        Assert.Equal("Пазар", body.GetProperty("name").GetString());
        Assert.Equal(0, body.GetProperty("sections").GetArrayLength());
        Assert.Equal(0, body.GetProperty("placements").GetArrayLength());
    }

    [Fact]
    public async Task Create_without_id_generates_one()
    {
        var id = await CreateStore();

        Assert.NotEqual(Guid.Empty, id);
        using var get = await _client.GetAsync($"/api/v2/stores/{id}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
    }

    [Fact]
    public async Task Create_with_existing_id_returns_409_problem()
    {
        var id = await CreateStore();

        using var response = await _client.PostAsJsonAsync("/api/v2/stores", new { id, name = "Other" });

        await AssertProblem(response, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Create_with_the_id_of_a_list_is_allowed_and_leaves_the_list_alone()
    {
        var id = Guid.NewGuid();
        using var list = await _client.PostAsJsonAsync("/api/v2/lists", new { id });

        using var response = await _client.PostAsJsonAsync("/api/v2/stores", new { id, name = "Shop" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var get = await _client.GetAsync($"/api/v2/lists/{id}");
        Assert.True((await ReadJson(get)).TryGetProperty("items", out _));
    }

    public static TheoryData<string> MalformedStores => new()
    {
        "",
        "null",
        "{not json",
        "{}",
        "{\"name\":null}",
        "{\"name\":\"   \"}",
        "{\"name\":5}",
        JsonSerializer.Serialize(new { name = new string('x', 101) }),
        "{\"id\":\"not-a-guid\",\"name\":\"Shop\"}",
        "{\"id\":\"00000000-0000-0000-0000-000000000000\",\"name\":\"Shop\"}",
    };

    [Theory]
    [MemberData(nameof(MalformedStores))]
    public async Task Create_with_malformed_body_returns_400_problem(string json)
    {
        using var response = await PostJson("/api/v2/stores", json);

        await AssertProblem(response, HttpStatusCode.BadRequest);
    }

    // ---- GET /api/v2/stores/{storeId} ----

    [Fact]
    public async Task Get_returns_200_with_sections_in_walking_order_placements_and_etag()
    {
        var storeId = await CreateStore();
        Guid dairy = Guid.NewGuid(), bakery = Guid.NewGuid();
        await PostOpsOk(storeId,
            new { opId = Guid.NewGuid(), type = "addSection", sectionId = dairy, name = "Dairy" },
            new { opId = Guid.NewGuid(), type = "addSection", sectionId = bakery, name = "Bakery", beforeSectionId = dairy },
            new { opId = Guid.NewGuid(), type = "place", name = "Bread", sectionId = bakery },
            new { opId = Guid.NewGuid(), type = "place", name = "Milk", barcode = Barcode, sectionId = dairy });

        using var response = await _client.GetAsync($"/api/v2/stores/{storeId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"4\"", response.Headers.ETag?.ToString());
        var body = await ReadJson(response);
        Assert.Equal(4, body.GetProperty("version").GetInt32());
        Assert.Equal(
            $$"""[{"id":"{{bakery}}","name":"Bakery"},{"id":"{{dairy}}","name":"Dairy"}]""",
            body.GetProperty("sections").GetRawText());
        Assert.Equal(
            $$"""[{"name":"Bread","sectionId":"{{bakery}}"},{"name":"Milk","barcode":"{{Barcode}}","sectionId":"{{dairy}}"}]""",
            body.GetProperty("placements").GetRawText());
    }

    [Theory]
    [InlineData("\"1\"", HttpStatusCode.NotModified)]
    [InlineData("W/\"1\"", HttpStatusCode.NotModified)]
    [InlineData("\"0\", \"1\"", HttpStatusCode.NotModified)]
    [InlineData("*", HttpStatusCode.NotModified)]
    [InlineData("\"0\"", HttpStatusCode.OK)]
    [InlineData("\"11\"", HttpStatusCode.OK)]
    [InlineData("1", HttpStatusCode.OK)] // not an entity tag: ignored
    public async Task Get_returns_304_without_a_body_only_when_if_none_match_names_the_version(string header, HttpStatusCode expected)
    {
        var storeId = await CreateStore();
        await PostOpsOk(storeId, new { opId = Guid.NewGuid(), type = "renameStore", name = "New name" });

        using var response = await GetIfNoneMatch(storeId, header);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("\"1\"", response.Headers.ETag?.ToString());
        Assert.Equal(expected == HttpStatusCode.NotModified, (await response.Content.ReadAsByteArrayAsync()).Length == 0);
    }

    [Fact]
    public async Task Get_with_the_old_version_returns_200_after_a_change()
    {
        var storeId = await CreateStore();
        using var before = await GetIfNoneMatch(storeId, "\"0\"");
        await PostOpsOk(storeId, new { opId = Guid.NewGuid(), type = "renameStore", name = "New name" });

        using var after = await GetIfNoneMatch(storeId, "\"0\"");

        Assert.Equal(HttpStatusCode.NotModified, before.StatusCode);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Equal("New name", (await ReadJson(after)).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Unknown_store_returns_404_problem()
    {
        using var get = await _client.GetAsync($"/api/v2/stores/{Guid.NewGuid()}");
        using var conditional = await GetIfNoneMatch(Guid.NewGuid(), "*");
        using var notAGuid = await _client.GetAsync("/api/v2/stores/not-a-guid");
        using var ops = await PostOps(Guid.NewGuid(), new { opId = Guid.NewGuid(), type = "renameStore", name = "Shop" });

        await AssertProblem(get, HttpStatusCode.NotFound);
        await AssertProblem(conditional, HttpStatusCode.NotFound);
        await AssertProblem(notAGuid, HttpStatusCode.NotFound);
        await AssertProblem(ops, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Stores_cannot_be_listed()
    {
        using var response = await _client.GetAsync("/api/v2/stores");

        await AssertProblem(response, HttpStatusCode.MethodNotAllowed);
    }

    // ---- POST /api/v2/stores/{storeId}/ops ----

    [Fact]
    public async Task Post_ops_returns_200_with_version_and_one_result_per_op()
    {
        var storeId = await CreateStore();
        Guid dairy = Guid.NewGuid(), bakery = Guid.NewGuid(), first = Guid.NewGuid();

        var body = await PostOpsOk(storeId,
            new { opId = first, type = "addSection", sectionId = dairy, name = "Мляко" },
            new { opId = Guid.NewGuid(), type = "addSection", sectionId = bakery, name = "Хляб" },
            new { opId = Guid.NewGuid(), type = "renameSection", sectionId = bakery, name = "мляко" },
            new { opId = Guid.NewGuid(), type = "moveSection", sectionId = bakery, beforeSectionId = dairy },
            new { opId = Guid.NewGuid(), type = "place", name = "Milk", sectionId = dairy },
            new { opId = Guid.NewGuid(), type = "place", name = "Milk", sectionId = Guid.NewGuid() },
            new { opId = Guid.NewGuid(), type = "unplace", name = "Bread" },
            new { opId = Guid.NewGuid(), type = "removeSection", sectionId = dairy },
            new { opId = first, type = "addSection", sectionId = dairy, name = "Мляко" });

        Assert.Equal(5, body.GetProperty("version").GetInt32());
        var results = body.GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(
            ["applied", "applied", "rejected", "applied", "applied", "rejected", "noop", "applied", "duplicate"],
            results.Select(r => r.GetProperty("status").GetString()));
        Assert.Equal("name_taken", results[2].GetProperty("reason").GetString());
        Assert.Equal("not_found", results[5].GetProperty("reason").GetString());
        Assert.Equal(["opId", "status"], results[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(first, results[0].GetProperty("opId").GetGuid());
    }

    [Fact]
    public async Task The_101st_section_is_rejected_with_store_full()
    {
        var storeId = await CreateStore();
        await PostOpsOk(storeId, [.. Enumerable.Range(1, 100).Select(i =>
            (object)new { opId = Guid.NewGuid(), type = "addSection", sectionId = Guid.NewGuid(), name = $"Aisle {i}" })]);

        var body = await PostOpsOk(storeId,
            new { opId = Guid.NewGuid(), type = "addSection", sectionId = Guid.NewGuid(), name = "Aisle 101" });

        Assert.Equal(100, body.GetProperty("version").GetInt32());
        var result = Assert.Single(body.GetProperty("results").EnumerateArray().ToList());
        Assert.Equal("rejected", result.GetProperty("status").GetString());
        Assert.Equal("store_full", result.GetProperty("reason").GetString());
    }

    // ---- the map (rule 7) ----

    [Fact]
    public async Task Map_and_boxes_are_returned_and_go_when_the_map_is_cleared()
    {
        var storeId = await CreateStore();
        Guid dairy = Guid.NewGuid(), bakery = Guid.NewGuid();
        await PostOpsOk(storeId,
            AddSection(dairy, "Dairy"),
            AddSection(bakery, "Bakery"),
            new { opId = Guid.NewGuid(), type = "setMap", map = new { columns = 10, rows = 8, entrance = new { x = 9, y = 0 } } },
            SetBox(dairy, 0, 6, 10, 2));

        var drawn = await GetStore(storeId);

        Assert.Equal(["id", "version", "name", "sections", "placements", "map"], drawn.EnumerateObject().Select(p => p.Name));
        Assert.Equal("""{"columns":10,"rows":8,"entrance":{"x":9,"y":0}}""", drawn.GetProperty("map").GetRawText());
        Assert.Equal(
            $$$"""[{"id":"{{{dairy}}}","name":"Dairy","box":{"x":0,"y":6,"width":10,"height":2}},{"id":"{{{bakery}}}","name":"Bakery"}]""",
            drawn.GetProperty("sections").GetRawText());

        await AssertResult(storeId, new { opId = Guid.NewGuid(), type = "setMap" }, "applied");

        var cleared = await GetStore(storeId);
        Assert.Equal(5, cleared.GetProperty("version").GetInt32());
        Assert.False(cleared.TryGetProperty("map", out _));
        Assert.All(cleared.GetProperty("sections").EnumerateArray(), s => Assert.False(s.TryGetProperty("box", out _)));
        await AssertResult(storeId, new { opId = Guid.NewGuid(), type = "setMap" }, "noop");
    }

    [Fact]
    public async Task Box_without_a_map_is_rejected_with_no_map()
    {
        var storeId = await CreateStore();
        var dairy = Guid.NewGuid();
        await PostOpsOk(storeId, AddSection(dairy, "Dairy"));

        await AssertResult(storeId, SetBox(dairy, 0, 0, 1, 1), "rejected", "no_map");
        await AssertResult(storeId, SetBox(Guid.NewGuid(), 0, 0, 1, 1), "rejected", "not_found");
        await AssertResult(storeId, new { opId = Guid.NewGuid(), type = "setBox", sectionId = dairy }, "noop");
    }

    [Fact]
    public async Task Box_entrance_and_smaller_map_are_rejected_with_out_of_bounds()
    {
        var storeId = await CreateStore();
        var dairy = Guid.NewGuid();
        await PostOpsOk(storeId, AddSection(dairy, "Dairy"), SetMap(10, 8), SetBox(dairy, 6, 6, 4, 2));
        var before = (await GetStore(storeId)).GetRawText();

        await AssertResult(storeId, SetBox(dairy, 7, 6, 4, 2), "rejected", "out_of_bounds");
        await AssertResult(storeId, SetBox(dairy, -1, 0, 1, 1), "rejected", "out_of_bounds");
        await AssertResult(
            storeId,
            new { opId = Guid.NewGuid(), type = "setMap", map = new { columns = 10, rows = 8, entrance = new { x = 10, y = 0 } } },
            "rejected",
            "out_of_bounds");
        await AssertResult(storeId, SetMap(9, 8), "rejected", "out_of_bounds");

        Assert.Equal(before, (await GetStore(storeId)).GetRawText());
    }

    [Fact]
    public async Task Removing_a_section_removes_its_box_so_the_map_can_shrink()
    {
        var storeId = await CreateStore();
        Guid dairy = Guid.NewGuid(), bakery = Guid.NewGuid();
        await PostOpsOk(storeId,
            AddSection(dairy, "Dairy"), AddSection(bakery, "Bakery"),
            SetMap(10, 8), SetBox(dairy, 6, 6, 4, 2), SetBox(bakery, 0, 0, 2, 2));

        await AssertResult(storeId, new { opId = Guid.NewGuid(), type = "removeSection", sectionId = dairy }, "applied");
        await AssertResult(storeId, SetMap(4, 4), "applied");

        var body = await GetStore(storeId);
        Assert.Equal("""{"columns":4,"rows":4}""", body.GetProperty("map").GetRawText());
        Assert.Equal(
            $$$"""[{"id":"{{{bakery}}}","name":"Bakery","box":{"x":0,"y":0,"width":2,"height":2}}]""",
            body.GetProperty("sections").GetRawText());
    }

    // ---- aisles (rule 9) ----

    [Fact]
    public async Task Aisle_is_returned_with_its_section_changed_and_cleared_by_null_or_by_leaving_it_out()
    {
        var storeId = await CreateStore();
        Guid dairy = Guid.NewGuid(), bakery = Guid.NewGuid(), drinks = Guid.NewGuid();
        await PostOpsOk(storeId,
            AddSection(dairy, "Dairy"), AddSection(bakery, "Bakery"), AddSection(drinks, "Drinks"),
            SetMap(10, 8), SetBox(dairy, 0, 0, 1, 1),
            SetAisle(dairy, 99), SetAisle(bakery, 99));

        Assert.Equal(
            $$$"""[{"id":"{{{dairy}}}","name":"Dairy","box":{"x":0,"y":0,"width":1,"height":1},"aisle":99},{"id":"{{{bakery}}}","name":"Bakery","aisle":99},{"id":"{{{drinks}}}","name":"Drinks"}]""",
            (await GetStore(storeId)).GetProperty("sections").GetRawText());

        await AssertResult(storeId, SetAisle(dairy, 1), "applied");
        await AssertResult(storeId, SetAisle(dairy, 1), "noop");
        var changed = await GetStore(storeId);
        Assert.Equal(8, changed.GetProperty("version").GetInt32());
        Assert.Equal(1, changed.GetProperty("sections")[0].GetProperty("aisle").GetInt32());

        var withNull = $$"""{"ops":[{"opId":"{{Guid.NewGuid()}}","type":"setAisle","sectionId":"{{dairy}}","aisle":null}]}""";
        using var response = await PostJson($"/api/v2/stores/{storeId}/ops", withNull);
        Assert.Equal("applied", (await ReadJson(response)).GetProperty("results")[0].GetProperty("status").GetString());
        await AssertResult(storeId, new { opId = Guid.NewGuid(), type = "setAisle", sectionId = bakery }, "applied");

        var cleared = await GetStore(storeId);
        Assert.Equal(10, cleared.GetProperty("version").GetInt32());
        Assert.All(cleared.GetProperty("sections").EnumerateArray(), s => Assert.False(s.TryGetProperty("aisle", out _)));
        await AssertResult(storeId, new { opId = Guid.NewGuid(), type = "setAisle", sectionId = bakery }, "noop");
    }

    [Fact]
    public async Task Aisle_of_an_unknown_or_removed_section_is_rejected_with_not_found()
    {
        var storeId = await CreateStore();
        var dairy = Guid.NewGuid();
        await PostOpsOk(storeId, AddSection(dairy, "Dairy"), SetAisle(dairy, 3));

        await AssertResult(storeId, SetAisle(Guid.NewGuid(), 1), "rejected", "not_found");
        await AssertResult(storeId, new { opId = Guid.NewGuid(), type = "removeSection", sectionId = dairy }, "applied");
        await AssertResult(storeId, SetAisle(dairy, 1), "rejected", "not_found");

        Assert.Equal(0, (await GetStore(storeId)).GetProperty("sections").GetArrayLength());
    }

    [Fact]
    public async Task Ops_of_a_client_that_does_not_know_aisles_leave_them_alone()
    {
        var storeId = await CreateStore();
        var dairy = Guid.NewGuid();
        await PostOpsOk(storeId, AddSection(dairy, "Dairy"), AddSection(Guid.NewGuid(), "Bakery"), SetAisle(dairy, 12));

        await PostOpsOk(storeId,
            new { opId = Guid.NewGuid(), type = "renameSection", sectionId = dairy, name = "Milk" },
            new { opId = Guid.NewGuid(), type = "moveSection", sectionId = dairy },
            new { opId = Guid.NewGuid(), type = "place", name = "Butter", sectionId = dairy },
            SetMap(10, 8),
            SetBox(dairy, 0, 0, 1, 1),
            new { opId = Guid.NewGuid(), type = "setMap" });

        Assert.Equal(
            $$"""{"id":"{{dairy}}","name":"Milk","aisle":12}""",
            (await GetStore(storeId)).GetProperty("sections")[1].GetRawText());
    }

    public static TheoryData<string> MalformedBatches => new()
    {
        "",
        "{not json",
        "{}",
        "{\"ops\":null}",
        "{\"ops\":[]}",
        "{\"ops\":[null]}",
        Batch([.. Enumerable.Range(0, 101).Select(i => Op("unplace", $"\"name\":\"x{i}\""))]),
        Batch("{\"opId\":\"" + Guid.NewGuid() + "\",\"name\":\"Shop\"}"),
        Batch("{\"type\":\"renameStore\",\"name\":\"Shop\"}"),
        Batch(Op("explode", "\"name\":\"Shop\"")),
        Batch(Op("setMap", "\"map\":{}")),
        Batch(Op("setMap", "\"map\":{\"columns\":10}")),
        Batch(Op("setMap", "\"map\":{\"columns\":3,\"rows\":10}")),
        Batch(Op("setMap", "\"map\":{\"columns\":10,\"rows\":41}")),
        Batch(Op("setMap", "\"map\":{\"columns\":10.5,\"rows\":10}")),
        Batch(Op("setMap", "\"map\":{\"columns\":10,\"rows\":10,\"entrance\":{\"x\":1}}")),
        Batch(Op("setBox", "\"box\":{\"x\":0,\"y\":0,\"width\":1,\"height\":1}")),
        Batch(Op("setBox", $"\"sectionId\":\"{Guid.NewGuid()}\",\"box\":{{\"x\":0,\"y\":0,\"width\":1}}")),
        Batch(Op("setBox", $"\"sectionId\":\"{Guid.NewGuid()}\",\"box\":{{\"x\":0,\"y\":0,\"width\":0,\"height\":1}}")),
        Batch(Op("setAisle", "\"aisle\":1")),
        Batch(Op("setAisle", $"\"sectionId\":\"{Guid.NewGuid()}\",\"aisle\":0")),
        Batch(Op("setAisle", $"\"sectionId\":\"{Guid.NewGuid()}\",\"aisle\":-1")),
        Batch(Op("setAisle", $"\"sectionId\":\"{Guid.NewGuid()}\",\"aisle\":100")),
        Batch(Op("setAisle", $"\"sectionId\":\"{Guid.NewGuid()}\",\"aisle\":1.5")),
        Batch(Op("setAisle", $"\"sectionId\":\"{Guid.NewGuid()}\",\"aisle\":\"1\"")),
        Batch(Op("addSection", "\"name\":\"Dairy\"")),
        Batch(Op("addSection", $"\"sectionId\":\"{Guid.NewGuid()}\"")),
        Batch(Op("moveSection", $"\"sectionId\":\"{Guid.NewGuid()}\",\"beforeSectionId\":\"x\"")),
        Batch(Op("place", $"\"sectionId\":\"{Guid.NewGuid()}\",\"name\":\"Milk\",\"barcode\":\"123\"")),
        Batch(Op("renameStore", "\"name\":\"Fine\""), Op("unplace", "\"name\":\" \"")),
    };

    [Theory]
    [MemberData(nameof(MalformedBatches))]
    public async Task Post_malformed_batch_returns_400_problem_and_stores_nothing(string json)
    {
        var storeId = await CreateStore();

        using var response = await PostJson($"/api/v2/stores/{storeId}/ops", json);

        await AssertProblem(response, HttpStatusCode.BadRequest);
        using var get = await _client.GetAsync($"/api/v2/stores/{storeId}");
        Assert.Equal(0, (await ReadJson(get)).GetProperty("version").GetInt32());
    }

    // ---- protection, as for lists ----

    [Fact]
    public async Task Body_over_256_KB_gets_413_problem()
    {
        var storeId = await CreateStore();
        var json = "{\"name\":\"Shop\",\"padding\":\"" + new string('x', (int)Protection.MaxRequestBodyBytes) + "\"}";

        using var create = await PostJson("/api/v2/stores", json);
        using var ops = await PostJson($"/api/v2/stores/{storeId}/ops", json);

        await AssertProblem(create, HttpStatusCode.RequestEntityTooLarge);
        await AssertProblem(ops, HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task Requests_over_the_rate_limit_get_429_problem_with_retry_after()
    {
        using var host = factory.WithWebHostBuilder(builder => builder
            .UseSetting("RateLimiting:PermitLimit", "1")
            .UseSetting("RateLimiting:Window", "01:00:00"));
        using var client = host.CreateClient();
        using var allowed = await client.GetAsync($"/api/v2/stores/{Guid.NewGuid()}");

        using var response = await client.GetAsync($"/api/v2/stores/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
        await AssertProblem(response, HttpStatusCode.TooManyRequests);
        Assert.True(response.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task Allowed_browser_origin_can_read_the_etag()
    {
        const string origin = "https://app.checkme.test";
        using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("Cors:AllowedOrigins:0", origin));
        using var client = host.CreateClient();
        var storeId = await CreateStore();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v2/stores/{storeId}");
        request.Headers.Add("Origin", origin);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("ETag", string.Join(",", response.Headers.GetValues("Access-Control-Expose-Headers")));
    }

    // ---- helpers ----

    private async Task<Guid> CreateStore()
    {
        using var response = await _client.PostAsJsonAsync("/api/v2/stores", new { name = "Shop" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadJson(response)).GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> GetStore(Guid storeId)
    {
        using var response = await _client.GetAsync($"/api/v2/stores/{storeId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJson(response);
    }

    private static object AddSection(Guid sectionId, string name) =>
        new { opId = Guid.NewGuid(), type = "addSection", sectionId, name };

    private static object SetMap(int columns, int rows) =>
        new { opId = Guid.NewGuid(), type = "setMap", map = new { columns, rows } };

    private static object SetBox(Guid sectionId, int x, int y, int width, int height) =>
        new { opId = Guid.NewGuid(), type = "setBox", sectionId, box = new { x, y, width, height } };

    private static object SetAisle(Guid sectionId, int aisle) =>
        new { opId = Guid.NewGuid(), type = "setAisle", sectionId, aisle };

    /// <summary>Posts one op and checks its status and reason.</summary>
    private async Task AssertResult(Guid storeId, object op, string status, string? reason = null)
    {
        var body = await PostOpsOk(storeId, op);
        var result = Assert.Single(body.GetProperty("results").EnumerateArray().ToList());
        Assert.Equal(status, result.GetProperty("status").GetString());
        Assert.Equal(reason, result.TryGetProperty("reason", out var found) ? found.GetString() : null);
    }

    private Task<HttpResponseMessage> GetIfNoneMatch(Guid storeId, string header)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v2/stores/{storeId}");
        Assert.True(request.Headers.TryAddWithoutValidation("If-None-Match", header));
        return _client.SendAsync(request);
    }

    private Task<HttpResponseMessage> PostOps(Guid storeId, params object[] ops) =>
        _client.PostAsJsonAsync($"/api/v2/stores/{storeId}/ops", new { ops });

    private async Task<JsonElement> PostOpsOk(Guid storeId, params object[] ops)
    {
        using var response = await PostOps(storeId, ops);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJson(response);
    }

    private Task<HttpResponseMessage> PostJson(string url, string json) =>
        _client.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    private static string Batch(params string[] ops) => "{\"ops\":[" + string.Join(",", ops) + "]}";

    private static string Op(string type, string fields) =>
        "{\"opId\":\"" + Guid.NewGuid() + "\",\"type\":\"" + type + "\"," + fields + "}";

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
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
