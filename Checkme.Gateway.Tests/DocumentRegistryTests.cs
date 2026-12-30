using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Checkme.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Checkme.Gateway.Tests;

/// <summary>CM-093: the documents of a party in docs/accounts-v1.md, every status of each call.</summary>
public sealed class DocumentRegistryTests : IDisposable
{
    private const string Parties = "/accounts/v1/parties";
    private readonly AccountsHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task A_member_registers_changes_lists_and_ends_documents()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var party = await CreateParty(anna);
        await Join(anna, boris, party);
        var (list, store) = (Guid.NewGuid(), Guid.NewGuid());

        using var created = await Put(boris, party, list, new { kind = "list", name = "  Weekly  ", access = "members", feedsInventory = true });
        Assert.Equal("no-store", created.Headers.CacheControl?.ToString());
        var first = $$"""{"id":"{{list}}","kind":"list","name":"Weekly","access":"members","feedsInventory":true,"ended":false}""";
        Assert.Equal(first, (await created.Json(HttpStatusCode.Created)).GetRawText());
        Assert.Equal(first, await Known(await Put(anna, party, list, new { kind = "list", name = "Weekly", access = "members", feedsInventory = true })));

        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = $$"""{"id":"{{store}}","kind":"store","name":"Corner shop","access":"link","feedsInventory":false,"ended":false}""";
        Assert.Equal(second, (await (await Put(anna, party, store, new { kind = "store", name = "Corner shop", access = "link" })).Json(HttpStatusCode.Created)).GetRawText());

        var changed = $$"""{"id":"{{list}}","kind":"list","name":"Party","access":"link","feedsInventory":false,"ended":false}""";
        Assert.Equal(changed, await Known(await Put(anna, party, list, new { kind = "list", name = "Party", access = "link", feedsInventory = false })));
        Assert.Equal($"[{changed},{second}]", await Documents(boris, party));

        Assert.Equal(HttpStatusCode.NoContent, (await boris.DeleteAsync($"{party}/documents/{list}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await boris.DeleteAsync($"{party}/documents/{list}")).StatusCode);

        // A late retry does not bring an ended document back.
        var ended = changed.Replace("\"ended\":false", "\"ended\":true");
        Assert.Equal(ended, await Known(await Put(boris, party, list, new { kind = "list", name = "Weekly", access = "members", feedsInventory = true })));
        Assert.Equal($"[{ended},{second}]", await Documents(anna, party));

        static async Task<string> Known(HttpResponseMessage response) => (await response.Json(HttpStatusCode.OK)).GetRawText();
    }

    [Fact]
    public async Task A_document_of_one_party_stays_out_of_reach_of_another()
    {
        var anna = await _host.SignedIn("Anna");
        var mallory = await _host.SignedIn("Mallory");
        var home = await CreateParty(anna);
        var cottage = await CreateParty(anna);
        var theirs = await CreateParty(mallory);
        var id = Guid.NewGuid();
        await (await Put(anna, home, id, AnyList)).Json(HttpStatusCode.Created);

        // Not even someone in both parties moves it, and ending it does not free it.
        for (var round = 0; round < 2; round++)
        {
            await (await Put(mallory, theirs, id, AnyList)).IsProblem(HttpStatusCode.Conflict, "other_party");
            await (await Put(anna, cottage, id, AnyList)).IsProblem(HttpStatusCode.Conflict, "other_party");
            await (await mallory.DeleteAsync($"{theirs}/documents/{id}")).IsProblem(HttpStatusCode.NotFound, "not_found");
            await (await mallory.DeleteAsync($"{home}/documents/{id}")).IsProblem(HttpStatusCode.NotFound, "not_found");
            await (await mallory.GetAsync($"{home}/documents")).IsProblem(HttpStatusCode.NotFound, "not_found");
            await (await Put(mallory, home, Guid.NewGuid(), AnyList)).IsProblem(HttpStatusCode.NotFound, "not_found");
            await (await anna.DeleteAsync($"{home}/documents/{Guid.NewGuid()}")).IsProblem(HttpStatusCode.NotFound, "not_found");
            Assert.Equal("[]", await Documents(mallory, theirs));
            Assert.Equal(round == 1, JsonDocument.Parse(await Documents(anna, home)).RootElement[0].GetProperty("ended").GetBoolean());
            Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{home}/documents/{id}")).StatusCode);
        }
    }

    [Fact]
    public async Task Of_many_parties_claiming_one_document_at_once_one_gets_it()
    {
        var browsers = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => _host.SignedIn($"Person {i}")));
        var parties = await Task.WhenAll(browsers.Select(owner => CreateParty(owner)));
        for (var round = 0; round < 10; round++)
        {
            var id = Guid.NewGuid();

            // Each asks twice, as an impatient client would.
            var responses = await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Put(browsers[i % 12], parties[i % 12], id, AnyList)));

            var winner = Array.FindIndex(responses, r => r.StatusCode == HttpStatusCode.Created) % 12;
            for (var i = 0; i < responses.Length; i++)
            {
                if (i % 12 != winner)
                {
                    await responses[i].IsProblem(HttpStatusCode.Conflict, "other_party");
                }
            }

            Assert.Equal(
                [HttpStatusCode.OK, HttpStatusCode.Created],
                new[] { responses[winner].StatusCode, responses[winner + 12].StatusCode }.Order());
            Assert.Equal(1, await _host.WithDatabase(db => db.Documents.CountAsync(d => d.Id == id)));
        }
    }

    [Fact]
    public async Task The_kind_of_a_document_never_changes()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var id = Guid.NewGuid();
        await (await Put(anna, party, id, AnyList)).Json(HttpStatusCode.Created);
        var before = await Documents(anna, party);

        await (await Put(anna, party, id, new { kind = "store", name = "Shop", access = "link" })).IsProblem(HttpStatusCode.BadRequest, "invalid");

        Assert.Equal(before, await Documents(anna, party));
    }

    [Theory]
    [InlineData("""{"name":"A","access":"link","feedsInventory":false}""", "kind")]
    [InlineData("""{"kind":"List","name":"A","access":"link","feedsInventory":false}""", "kind")]
    [InlineData("""{"kind":"list","access":"link","feedsInventory":false}""", "name")]
    [InlineData("""{"kind":"list","name":"  ","access":"link","feedsInventory":false}""", "name")]
    [InlineData("""{"kind":"list","name":"A","feedsInventory":false}""", "access")]
    [InlineData("""{"kind":"list","name":"A","access":"everyone","feedsInventory":false}""", "access")]
    [InlineData("""{"kind":"list","name":"A","access":"link"}""", "feedsInventory")]
    [InlineData("""{"kind":"store","name":"A","access":"link","feedsInventory":true}""", "feedsInventory")]
    [InlineData("""{"kind":0,"name":"A","access":"link","feedsInventory":false}""", "body")]
    [InlineData("""{"kind":"list","name":"A","access":"link","feedsInventory":"no"}""", "body")]
    [InlineData("", "body")]
    public async Task A_malformed_body_is_400(string body, string field)
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);

        using var response = await anna.PutAsync(
            $"{party}/documents/{Guid.NewGuid()}", new StringContent(body, Encoding.UTF8, "application/json"));

        var problem = await response.Json(HttpStatusCode.BadRequest);
        Assert.Equal("invalid", problem.GetProperty("code").GetString());
        Assert.Equal(field, Assert.Single(problem.GetProperty("errors").EnumerateObject()).Name);
        Assert.Equal("[]", await Documents(anna, party));
    }

    [Fact]
    public async Task Names_have_up_to_100_characters_and_the_empty_id_is_refused()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var name = new string('ж', 100);

        await (await Put(anna, party, Guid.NewGuid(), new { kind = "store", name, access = "link", feedsInventory = false })).Json(HttpStatusCode.Created);
        await (await Put(anna, party, Guid.NewGuid(), new { kind = "store", name = name + "ж", access = "link" })).IsProblem(HttpStatusCode.BadRequest, "invalid");
        await (await Put(anna, party, Guid.Empty, AnyList)).IsProblem(HttpStatusCode.BadRequest, "invalid");
    }

    [Fact]
    public async Task Without_a_session_401_and_changes_from_elsewhere_403()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var document = Guid.NewGuid();
        await (await Put(anna, party, document, AnyList)).Json(HttpStatusCode.Created);
        var before = await Documents(anna, party);

        var guest = _host.Browser();
        await (await guest.GetAsync($"{party}/documents")).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await Put(guest, party, document, AnyList)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await guest.DeleteAsync($"{party}/documents/{document}")).IsProblem(HttpStatusCode.Unauthorized, "signed_out");

        anna.DefaultRequestHeaders.Remove("Origin");
        await (await Put(anna, party, document, new { kind = "list", name = "B", access = "link", feedsInventory = false })).IsProblem(HttpStatusCode.Forbidden, "bad_origin");
        await (await anna.DeleteAsync($"{party}/documents/{document}")).IsProblem(HttpStatusCode.Forbidden, "bad_origin");
        Assert.Equal(before, await Documents(anna, party));
    }

    // ---- Helpers

    private static object AnyList => new { kind = "list", name = "Weekly", access = "members", feedsInventory = false };

    internal static Task<HttpResponseMessage> Put(HttpClient browser, string party, Guid id, object document) =>
        browser.PutAsJsonAsync($"{party}/documents/{id}", document);

    internal static async Task<string> CreateParty(HttpClient owner, string? kind = null) =>
        $"{Parties}/{(await (await owner.PostAsJsonAsync(Parties, new { name = "Home", kind })).Json(HttpStatusCode.Created)).GetProperty("id")}";

    internal static async Task Join(HttpClient owner, HttpClient guest, string party, string? role = null)
    {
        var invitation = await (await owner.PostAsync($"{party}/invitations", role is null ? null : JsonContent.Create(new { role }))).Json(HttpStatusCode.Created);
        await (await guest.PostAsJsonAsync("/accounts/v1/invitations/accept", new { token = invitation.GetProperty("token").GetString() })).Json(HttpStatusCode.OK);
    }

    private static async Task<string> Documents(HttpClient member, string party) =>
        (await (await member.GetAsync($"{party}/documents")).Json(HttpStatusCode.OK)).GetRawText();
}
