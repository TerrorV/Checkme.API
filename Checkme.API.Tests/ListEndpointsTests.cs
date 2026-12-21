using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Checkme.API.Tests;

/// <summary>
/// The list endpoints against the in-memory host: every status code of the api-v2.md endpoint table
/// for create list, get list, post ops and get changes (410 for a trimmed log: ChangeLogRetentionTests).
/// </summary>
public sealed class ListEndpointsTests(CheckmeApiFactory factory) : IClassFixture<CheckmeApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    // ---- POST /api/v2/lists ----

    [Fact]
    public async Task Create_without_body_returns_201_with_a_new_empty_list()
    {
        using var response = await _client.PostAsync("/api/v2/lists", content: null);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ReadJson(response);
        var id = body.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(0, body.GetProperty("version").GetInt32());
        Assert.Equal(0, body.GetProperty("items").GetArrayLength());
        Assert.Equal($"/api/v2/lists/{id}", response.Headers.Location?.OriginalString);

        using var get = await _client.GetAsync($"/api/v2/lists/{id}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
    }

    [Fact]
    public async Task Create_with_id_returns_201_with_that_id_at_version_0()
    {
        var id = Guid.NewGuid();

        using var response = await _client.PostAsJsonAsync("/api/v2/lists", new { id });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ReadJson(response);
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal(0, body.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Create_with_empty_object_generates_an_id()
    {
        using var response = await PostJson("/api/v2/lists", "{}");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotEqual(Guid.Empty, (await ReadJson(response)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Create_with_existing_id_returns_409_problem()
    {
        var id = await CreateList();

        using var response = await _client.PostAsJsonAsync("/api/v2/lists", new { id });

        await AssertProblem(response, HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("{\"id\":\"not-a-guid\"}")]
    [InlineData("{\"id\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{not json")]
    public async Task Create_with_malformed_body_returns_400_problem(string json)
    {
        using var response = await PostJson("/api/v2/lists", json);

        await AssertProblem(response, HttpStatusCode.BadRequest);
    }

    // ---- GET /api/v2/lists/{listId} ----

    [Fact]
    public async Task Get_returns_200_with_live_items_only()
    {
        var listId = await CreateList();
        var milk = Guid.NewGuid();
        var bread = Guid.NewGuid();
        await PostOpsOk(listId,
            new { opId = Guid.NewGuid(), type = "add", itemId = milk, name = "Milk", quantity = 1.5m, unit = "l" },
            new { opId = Guid.NewGuid(), type = "add", itemId = bread, name = "Bread" },
            new { opId = Guid.NewGuid(), type = "setState", itemId = milk, state = "done" },
            new { opId = Guid.NewGuid(), type = "remove", itemId = bread });

        using var response = await _client.GetAsync($"/api/v2/lists/{listId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJson(response);
        Assert.Equal(listId, body.GetProperty("id").GetGuid());
        Assert.Equal(4, body.GetProperty("version").GetInt32());
        var item = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal(milk, item.GetProperty("id").GetGuid());
        Assert.Equal("Milk", item.GetProperty("name").GetString());
        Assert.Equal("done", item.GetProperty("state").GetString());
        Assert.Equal(1.5m, item.GetProperty("quantity").GetDecimal());
        Assert.Equal("l", item.GetProperty("unit").GetString());
        Assert.EndsWith("Z", item.GetProperty("updatedAt").GetString());
        Assert.False(item.TryGetProperty("removed", out _));
    }

    [Fact]
    public async Task Get_omits_absent_quantity_and_unit()
    {
        var listId = await CreateList();
        await PostOpsOk(listId, new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = "Eggs" });

        var item = (await ReadJson(await _client.GetAsync($"/api/v2/lists/{listId}")))
            .GetProperty("items")[0];

        Assert.False(item.TryGetProperty("quantity", out _));
        Assert.False(item.TryGetProperty("unit", out _));
    }

    [Theory]
    [InlineData("/api/v2/lists/{0}")]
    [InlineData("/api/v2/lists/not-a-guid")]
    public async Task Get_unknown_list_returns_404_problem(string template)
    {
        using var response = await _client.GetAsync(string.Format(template, Guid.NewGuid()));

        await AssertProblem(response, HttpStatusCode.NotFound);
    }

    // ---- POST /api/v2/lists/{listId}/ops ----

    [Fact]
    public async Task Post_ops_returns_200_with_version_and_one_result_per_op()
    {
        var listId = await CreateList();
        var milk = Guid.NewGuid();
        var other = Guid.NewGuid();
        var addOp = Guid.NewGuid();
        await PostOpsOk(listId, new { opId = Guid.NewGuid(), type = "add", itemId = other, name = "Butter" });

        var body = await PostOpsOk(listId,
            new { opId = addOp, type = "add", itemId = milk, name = "Milk" },
            new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = " milk " },
            new { opId = Guid.NewGuid(), type = "setState", itemId = milk, state = "outstanding" },
            new { opId = Guid.NewGuid(), type = "rename", itemId = milk, name = "Butter" },
            new { opId = Guid.NewGuid(), type = "setQuantity", itemId = Guid.NewGuid(), quantity = 2 },
            new { opId = addOp, type = "add", itemId = milk, name = "Milk" });

        Assert.Equal(2, body.GetProperty("version").GetInt32());
        var results = body.GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(6, results.Count);
        Assert.Equal(addOp, results[0].GetProperty("opId").GetGuid());
        Assert.Equal(milk, results[0].GetProperty("itemId").GetGuid());
        Assert.Equal(
            ["applied", "merged", "noop", "rejected", "rejected", "duplicate"],
            results.Select(r => r.GetProperty("status").GetString()));
        Assert.Equal(milk, results[1].GetProperty("itemId").GetGuid());
        Assert.Equal("name_taken", results[3].GetProperty("reason").GetString());
        Assert.Equal("not_found", results[4].GetProperty("reason").GetString());
        Assert.False(results[0].TryGetProperty("reason", out _));
    }

    [Fact]
    public async Task Post_ops_to_unknown_list_returns_404_problem()
    {
        using var response = await PostOps(Guid.NewGuid(),
            new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = "Milk" });

        await AssertProblem(response, HttpStatusCode.NotFound);
    }

    public static TheoryData<string> MalformedBatches => new()
    {
        "{not json",
        "{}",
        "{\"ops\":null}",
        "{\"ops\":{}}",
        "{\"ops\":[]}",
        "{\"ops\":[null]}",
        Batch(Enumerable.Range(0, 101).Select(_ => AddJson("x" + Guid.NewGuid())).ToArray()),
        Batch("{\"opId\":\"" + Guid.NewGuid() + "\",\"itemId\":\"" + Guid.NewGuid() + "\",\"name\":\"Milk\"}"),
        Batch("{\"opId\":\"" + Guid.NewGuid() + "\",\"type\":\"explode\",\"itemId\":\"" + Guid.NewGuid() + "\"}"),
        Batch("{\"opId\":\"" + Guid.NewGuid() + "\",\"type\":0,\"itemId\":\"" + Guid.NewGuid() + "\",\"name\":\"Milk\"}"),
        Batch("{\"type\":\"add\",\"itemId\":\"" + Guid.NewGuid() + "\",\"name\":\"Milk\"}"),
        Batch("{\"opId\":\"" + Guid.NewGuid() + "\",\"type\":\"add\",\"name\":\"Milk\"}"),
        Batch("{\"opId\":\"not-a-guid\",\"type\":\"add\",\"itemId\":\"" + Guid.NewGuid() + "\",\"name\":\"Milk\"}"),
        Batch(AddJson("   ")),
        Batch(AddJson(new string('a', 201))),
        Batch(AddJson("Milk", ",\"unit\":\"kg\"")),
        Batch(AddJson("Milk", ",\"quantity\":0")),
        Batch(AddJson("Milk", ",\"quantity\":1.0001")),
        Batch(AddJson("Milk", ",\"quantity\":1,\"unit\":\"bucket\"")),
        Batch(AddJson("Milk", ",\"quantity\":\"2\"")), // numbers are JSON numbers (openapi-v2.json)
        Batch("{\"opId\":\"" + Guid.NewGuid() + "\",\"type\":\"setState\",\"itemId\":\"" + Guid.NewGuid() + "\"}"),
        Batch("{\"opId\":\"" + Guid.NewGuid() + "\",\"type\":\"setState\",\"itemId\":\"" + Guid.NewGuid() + "\",\"state\":\"lost\"}"),
        Batch(AddJson("Milk"), AddJson("")),
        Batch(AddJson("Milk", ",\"barcode\":\"1234567\"")),
        Batch(AddJson("Milk", ",\"barcode\":\"123456789012345\"")),
        Batch(AddJson("Milk", ",\"barcode\":\"59012341234x7\"")),
        Batch(AddJson("Milk", ",\"barcode\":\"\"")),
        Batch(AddJson("Milk", ",\"barcode\":5901234123457")), // a string, so leading zeros survive
        Batch(AddJson("Milk"), "{\"opId\":\"" + Guid.NewGuid() + "\",\"type\":\"setBarcode\",\"itemId\":\"" + Guid.NewGuid() + "\",\"barcode\":\"123\"}"),
    };

    [Theory]
    [MemberData(nameof(MalformedBatches))]
    public async Task Post_malformed_batch_returns_400_problem_and_stores_nothing(string json)
    {
        var listId = await CreateList();

        using var response = await PostJson($"/api/v2/lists/{listId}/ops", json);

        await AssertProblem(response, HttpStatusCode.BadRequest);
        var list = await ReadJson(await _client.GetAsync($"/api/v2/lists/{listId}"));
        Assert.Equal(0, list.GetProperty("version").GetInt32());
        Assert.Equal(0, list.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Post_batch_of_100_ops_is_accepted()
    {
        var listId = await CreateList();

        using var response = await PostJson(
            $"/api/v2/lists/{listId}/ops",
            Batch(Enumerable.Range(0, 100).Select(i => AddJson($"item {i}")).ToArray()));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(100, (await ReadJson(response)).GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Post_malformed_batch_answers_400_even_for_an_unknown_list()
    {
        using var response = await PostJson($"/api/v2/lists/{Guid.NewGuid()}/ops", "{\"ops\":[]}");

        await AssertProblem(response, HttpStatusCode.BadRequest);
    }

    // ---- GET /api/v2/lists/{listId}/changes?since= ----

    [Fact]
    public async Task Changes_returns_200_with_changes_after_since_ascending()
    {
        var listId = await CreateList();
        var milk = Guid.NewGuid();
        await PostOpsOk(listId,
            new { opId = Guid.NewGuid(), type = "add", itemId = milk, name = "Milk" },
            new { opId = Guid.NewGuid(), type = "rename", itemId = milk, name = "Oat milk" },
            new { opId = Guid.NewGuid(), type = "setState", itemId = milk, state = "done" },
            new { opId = Guid.NewGuid(), type = "setQuantity", itemId = milk, quantity = 2, unit = "l" },
            new { opId = Guid.NewGuid(), type = "remove", itemId = milk });

        using var response = await _client.GetAsync($"/api/v2/lists/{listId}/changes?since=1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJson(response);
        Assert.Equal(5, body.GetProperty("version").GetInt32());
        var changes = body.GetProperty("changes").EnumerateArray().ToList();
        Assert.Equal([2, 3, 4, 5], changes.Select(c => c.GetProperty("version").GetInt32()));
        Assert.Equal(
            ["renamed", "stateChanged", "quantityChanged", "removed"],
            changes.Select(c => c.GetProperty("kind").GetString()));
        Assert.Equal($"{listId}:2", changes[0].GetProperty("changeId").GetString());
        Assert.Equal("Oat milk", changes[0].GetProperty("item").GetProperty("name").GetString());
        Assert.Equal(milk, changes[3].GetProperty("item").GetProperty("id").GetGuid());
        Assert.EndsWith("Z", changes[0].GetProperty("at").GetString());
    }

    [Fact]
    public async Task Changes_since_current_version_is_empty()
    {
        var listId = await CreateList();
        await PostOpsOk(listId, new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = "Milk" });

        var body = await ReadJson(await _client.GetAsync($"/api/v2/lists/{listId}/changes?since=1"));

        Assert.Equal(1, body.GetProperty("version").GetInt32());
        Assert.Equal(0, body.GetProperty("changes").GetArrayLength());
    }

    [Fact]
    public async Task Changes_of_unknown_list_returns_404_problem()
    {
        using var response = await _client.GetAsync($"/api/v2/lists/{Guid.NewGuid()}/changes?since=0");

        await AssertProblem(response, HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?since=")]
    [InlineData("?since=abc")]
    [InlineData("?since=-1")]
    public async Task Changes_with_missing_or_invalid_since_returns_400_problem(string query)
    {
        var listId = await CreateList();

        using var response = await _client.GetAsync($"/api/v2/lists/{listId}/changes{query}");

        await AssertProblem(response, HttpStatusCode.BadRequest);
    }

    // ---- barcode (CM-060) ----

    [Fact]
    public async Task Add_with_barcode_shows_it_in_the_list_and_the_change_feed()
    {
        var listId = await CreateList();
        await PostOpsOk(listId,
            new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = "Milk", barcode = "0012345678905" },
            new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = "Bread" });

        var items = (await GetJson($"/api/v2/lists/{listId}")).GetProperty("items");
        var changes = (await GetJson($"/api/v2/lists/{listId}/changes?since=0")).GetProperty("changes");

        Assert.Equal("0012345678905", items[0].GetProperty("barcode").GetString());
        Assert.False(items[1].TryGetProperty("barcode", out _));
        Assert.Equal("added", changes[0].GetProperty("kind").GetString());
        Assert.Equal("0012345678905", changes[0].GetProperty("item").GetProperty("barcode").GetString());
        Assert.False(changes[1].GetProperty("item").TryGetProperty("barcode", out _));
    }

    [Fact]
    public async Task SetBarcode_sets_and_clears_and_the_change_feed_shows_both()
    {
        var listId = await CreateList();
        var milk = Guid.NewGuid();
        await PostOpsOk(listId, new { opId = Guid.NewGuid(), type = "add", itemId = milk, name = "Milk", quantity = 2, unit = "l" });

        await PostOpsOk(listId, new { opId = Guid.NewGuid(), type = "setBarcode", itemId = milk, barcode = "96385074" });
        var set = (await GetJson($"/api/v2/lists/{listId}")).GetProperty("items")[0];
        await PostOpsOk(listId, new { opId = Guid.NewGuid(), type = "setBarcode", itemId = milk });
        var cleared = (await GetJson($"/api/v2/lists/{listId}")).GetProperty("items")[0];

        Assert.Equal("96385074", set.GetProperty("barcode").GetString());
        Assert.False(cleared.TryGetProperty("barcode", out _));
        Assert.Equal(2m, cleared.GetProperty("quantity").GetDecimal());
        var changes = (await GetJson($"/api/v2/lists/{listId}/changes?since=1")).GetProperty("changes");
        Assert.Equal(2, changes.GetArrayLength());

        // No new kind: consumers written before the barcode reject kinds they do not know (api-v2.md).
        Assert.All(changes.EnumerateArray(), c => Assert.Equal("quantityChanged", c.GetProperty("kind").GetString()));
        Assert.Equal("96385074", changes[0].GetProperty("item").GetProperty("barcode").GetString());
        Assert.False(changes[1].GetProperty("item").TryGetProperty("barcode", out _));
    }

    [Fact]
    public async Task Replayed_barcode_ops_write_once()
    {
        var listId = await CreateList();
        var milk = Guid.NewGuid();
        var add = new { opId = Guid.NewGuid(), type = "add", itemId = milk, name = "Milk", barcode = "96385074" };
        var set = new { opId = Guid.NewGuid(), type = "setBarcode", itemId = milk, barcode = "5901234123457" };
        await PostOpsOk(listId, add, set);
        await PostOpsOk(listId, new { opId = Guid.NewGuid(), type = "setBarcode", itemId = milk, barcode = "12345678" });

        var replay = await PostOpsOk(listId, add, set);

        Assert.All(replay.GetProperty("results").EnumerateArray(), r => Assert.Equal("duplicate", r.GetProperty("status").GetString()));
        Assert.Equal(3, replay.GetProperty("version").GetInt32());
        Assert.Equal(3, (await GetJson($"/api/v2/lists/{listId}/changes?since=0")).GetProperty("changes").GetArrayLength());
        var item = Assert.Single((await GetJson($"/api/v2/lists/{listId}")).GetProperty("items").EnumerateArray());
        Assert.Equal("12345678", item.GetProperty("barcode").GetString());
    }

    // ---- helpers ----

    private async Task<JsonElement> GetJson(string url)
    {
        using var response = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJson(response);
    }

    private async Task<Guid> CreateList()
    {
        using var response = await _client.PostAsync("/api/v2/lists", content: null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadJson(response)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> PostOps(Guid listId, params object[] ops) =>
        _client.PostAsJsonAsync($"/api/v2/lists/{listId}/ops", new { ops });

    private async Task<JsonElement> PostOpsOk(Guid listId, params object[] ops)
    {
        using var response = await PostOps(listId, ops);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJson(response);
    }

    private Task<HttpResponseMessage> PostJson(string url, string json) =>
        _client.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    private static string Batch(params string[] ops) => "{\"ops\":[" + string.Join(",", ops) + "]}";

    private static string AddJson(string name, string extra = "") =>
        "{\"opId\":\"" + Guid.NewGuid() + "\",\"type\":\"add\",\"itemId\":\"" + Guid.NewGuid() + "\",\"name\":"
        + JsonSerializer.Serialize(name) + extra + "}";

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
