using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Checkme.API.Tests;

/// <summary>
/// CM-015 over HTTP: <c>GET /changes?since=</c> answers from the retained log (<c>ChangeLog:MaxChangesPerList</c>)
/// and is <c>410</c> when <c>since</c> is older than the oldest kept change.
/// </summary>
public sealed class ChangeLogRetentionTests(CheckmeApiFactory factory) : IClassFixture<CheckmeApiFactory>
{
    private WebApplicationFactory<Program> KeepingLast(int changes) =>
        factory.WithWebHostBuilder(builder => builder.UseSetting("ChangeLog:MaxChangesPerList", changes.ToString()));

    [Fact]
    public async Task Since_older_than_the_oldest_kept_change_returns_410_problem_and_the_boundary_returns_200()
    {
        using var host = KeepingLast(3);
        using var client = host.CreateClient();
        var listId = await CreateList(client);
        for (var i = 0; i < 5; i++)
        {
            await AddItem(client, listId, $"item {i}"); // versions 1..5; the log keeps 3, 4, 5
        }

        // Boundary: since=2 asks for 3.., which is exactly what is kept.
        using var boundary = await client.GetAsync($"/api/v2/lists/{listId}/changes?since=2");
        Assert.Equal(HttpStatusCode.OK, boundary.StatusCode);
        var body = await ReadJson(boundary);
        Assert.Equal(5, body.GetProperty("version").GetInt32());
        Assert.Equal([3, 4, 5], body.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("version").GetInt32()));

        // One less needs version 2, which was trimmed.
        foreach (var since in new[] { 1, 0 })
        {
            using var gone = await client.GetAsync($"/api/v2/lists/{listId}/changes?since={since}");
            Assert.Equal(HttpStatusCode.Gone, gone.StatusCode);
            Assert.Equal("application/problem+json", gone.Content.Headers.ContentType?.MediaType);
            var problem = await ReadJson(gone);
            Assert.Equal(410, problem.GetProperty("status").GetInt32());
            Assert.False(string.IsNullOrEmpty(problem.GetProperty("title").GetString()));
            Assert.Contains("oldest answerable since is 2", problem.GetProperty("detail").GetString());
        }

        // The list itself and later changes are unaffected.
        using var current = await client.GetAsync($"/api/v2/lists/{listId}/changes?since=5");
        Assert.Equal(0, (await ReadJson(current)).GetProperty("changes").GetArrayLength());
        using var list = await client.GetAsync($"/api/v2/lists/{listId}");
        Assert.Equal(5, (await ReadJson(list)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Default_configuration_does_not_trim_short_logs()
    {
        using var client = factory.CreateClient();
        var listId = await CreateList(client);
        for (var i = 0; i < 5; i++)
        {
            await AddItem(client, listId, $"item {i}");
        }

        using var response = await client.GetAsync($"/api/v2/lists/{listId}/changes?since=0");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5, (await ReadJson(response)).GetProperty("changes").GetArrayLength());
    }

    [Fact]
    public async Task Since_zero_on_a_new_list_is_not_gone()
    {
        using var host = KeepingLast(1);
        using var client = host.CreateClient();
        var listId = await CreateList(client);

        using var response = await client.GetAsync($"/api/v2/lists/{listId}/changes?since=0");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, (await ReadJson(response)).GetProperty("version").GetInt32());
    }

    private static async Task<Guid> CreateList(HttpClient client)
    {
        using var response = await client.PostAsync("/api/v2/lists", content: null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadJson(response)).GetProperty("id").GetGuid();
    }

    private static async Task AddItem(HttpClient client, Guid listId, string name)
    {
        using var response = await client.PostAsJsonAsync($"/api/v2/lists/{listId}/ops",
            new { ops = new[] { new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name } } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}
