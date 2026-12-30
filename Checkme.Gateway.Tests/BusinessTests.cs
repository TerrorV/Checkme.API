using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Checkme.Accounts;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>
/// CM-134: "Businesses and staff" of docs/accounts-v1.md. Lists and stores for staff are in
/// <see cref="DocumentGateTests"/>, their stock is in <see cref="InventoryGateTests"/>.
/// </summary>
public sealed class BusinessTests : IDisposable
{
    private const string Me = "/accounts/v1/me";
    private const string Parties = "/accounts/v1/parties";
    private const string Look = "/accounts/v1/invitations/look";
    private const string Accept = "/accounts/v1/invitations/accept";
    private static readonly string[] Callers = ["owner", "member", "staff", "other account", "guest"];

    /// <summary>What each of <see cref="Callers"/> gets, for every call of accounts-v1.md. {v} is a member the caller is not, {self} the caller.</summary>
    private static readonly (string Call, object? Body, string[] Expected)[] Table =
    [
        ("GET /providers", null, ["200", "200", "200", "200", "200"]),
        ("GET /signin/test", null, ["200", "200", "200", "200", "200"]),
        ("GET /signin/test/callback", null, ["404 not_found", "404 not_found", "404 not_found", "404 not_found", "404 not_found"]),
        ("POST /signin/test", null, ["400 invalid", "400 invalid", "400 invalid", "400 invalid", "400 invalid"]),
        ("POST /signout", null, ["204", "204", "204", "204", "204"]),
        ("GET /me", null, ["200", "200", "200", "200", "401 signed_out"]),
        ("PATCH /me", new { displayName = "Me" }, ["200", "200", "200", "200", "401 signed_out"]),
        ("DELETE /me", null, ["409 last_owner", "204", "204", "204", "401 signed_out"]),
        ("GET /me/record", null, ["200", "200", "200", "200", "401 signed_out"]),
        ("POST /parties", new { name = "Mine", kind = "business" }, ["201", "201", "201", "201", "401 signed_out"]),
        ("GET /parties/{p}", null, ["200", "200", "200", "404 not_found", "401 signed_out"]),
        ("PATCH /parties/{p}", new { name = "Mine" }, ["200", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("PATCH /parties/{p}", new { kind = "business" }, ["200", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("DELETE /parties/{p}", null, ["204", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("PATCH /parties/{p}/members/{v}", new { role = "staff" }, ["200", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("PATCH /parties/{p}/members/{self}", new { role = "owner" }, ["200", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("DELETE /parties/{p}/members/{v}", null, ["204", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("DELETE /parties/{p}/members/{self}", null, ["409 last_owner", "204", "204", "404 not_found", "401 signed_out"]),
        ("POST /parties/{p}/invitations", null, ["201", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("POST /parties/{p}/invitations", new { role = "staff" }, ["201", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("GET /parties/{p}/invitations", null, ["200", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("DELETE /parties/{p}/invitations/{i}", null, ["204", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("POST /invitations/look", new { token = "{t}" }, ["200", "200", "200", "200", "401 signed_out"]),
        ("POST /invitations/accept", new { token = "{t}" }, ["200", "200", "200", "200", "401 signed_out"]),
        ("GET /parties/{p}/documents", null, ["200", "200", "403 owner_or_member_only", "404 not_found", "401 signed_out"]),
        ("PUT /parties/{p}/documents/{new}", AnyStore, ["201", "201", "403 owner_or_member_only", "404 not_found", "401 signed_out"]),
        ("PUT /parties/{p}/documents/{d}", AnyStore, ["200", "200", "403 owner_or_member_only", "404 not_found", "401 signed_out"]),
        ("DELETE /parties/{p}/documents/{d}", null, ["204", "204", "403 owner_or_member_only", "404 not_found", "401 signed_out"]),
        ("GET /parties/{p}/export/size", null, ["503 export_unavailable", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]), // no Checkme.API here
        ("POST /parties/{p}/export", null, ["202", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("GET /parties/{p}/export", null, ["404 not_found", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]), // there is none
        ("GET /parties/{p}/export/file", null, ["404 not_found", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
        ("DELETE /parties/{p}/export", null, ["204", "403 owner_only", "403 owner_only", "404 not_found", "401 signed_out"]),
    ];

    private readonly AccountsHost _host = new(("ReverseProxy:Clusters:checkme:Destinations:local:Address", "http://127.0.0.1:9"));

    private static object AnyStore => new { kind = "store", name = "Mill", access = "members" };

    public void Dispose() => _host.Dispose();

    // ---- Each route and role

    public static TheoryData<int, string> Rows()
    {
        var rows = new TheoryData<int, string>();
        for (var row = 0; row < Table.Length; row++)
        {
            foreach (var caller in Callers)
            {
                rows.Add(row, caller);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task Each_role_can_do_what_is_its_own(int row, string caller)
    {
        var (call, body, expected) = Table[row];
        var anna = await _host.SignedIn("Anna");
        var party = await Create(anna, "business");
        var people = new Dictionary<string, HttpClient>
        {
            ["owner"] = anna,
            ["member"] = await Joined(anna, party, "Boris", "member"),
            ["staff"] = await Joined(anna, party, "Stefan", "staff"),
            ["other account"] = await _host.SignedIn("Mallory"),
            ["guest"] = _host.Browser(),
        };
        var vera = await Joined(anna, party, "Vera", "member");
        var document = Guid.NewGuid();
        await (await Put(anna, party, document, AnyStore)).Json(HttpStatusCode.Created);
        var invitation = await Invite(anna, party, "member");
        var before = await Everything(anna, party);
        var browser = people[caller];
        var self = caller == "guest" ? Guid.NewGuid() : await AccountId(browser);

        var path = call.Split(' ')[1]
            .Replace("/parties/{p}", party["/accounts/v1".Length..]).Replace("{v}", $"{await AccountId(vera)}").Replace("{self}", $"{self}")
            .Replace("{i}", $"{invitation.GetProperty("id")}").Replace("{d}", $"{document}").Replace("{new}", $"{Guid.NewGuid()}");
        using var request = new HttpRequestMessage(new HttpMethod(call.Split(' ')[0]), "/accounts/v1" + path);
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body).Replace("{t}", Token(invitation)), Encoding.UTF8, "application/json");
        }

        using var response = await browser.SendAsync(request);

        var answer = expected[Array.IndexOf(Callers, caller)].Split(' ');
        if (answer is [var status, var code])
        {
            await response.IsProblem((HttpStatusCode)int.Parse(status), code);
            Assert.Equal(before, await Everything(anna, party));
        }
        else
        {
            Assert.Equal(answer[0], $"{(int)response.StatusCode}");
        }
    }

    [Fact]
    public void The_table_has_every_route()
    {
        var routes = _host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/accounts/v1/", StringComparison.Ordinal))
            .SelectMany(e => e.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Select(method => $"{method} {e.RoutePattern.RawText!["/accounts/v1".Length..]}"));

        Assert.Equal(routes.Select(Shape).Distinct().Order(), Table.Select(row => Shape(row.Call)).Distinct().Order());

        // Without the names of the parameters.
        static string Shape(string call) => string.Join('/', call.Split('/').Select(part => part.StartsWith('{') ? "{}" : part)).Replace("signin/{}", "signin/test");
    }

    [Fact]
    public async Task Staff_see_the_party_and_who_is_in_it()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await Create(anna, "business");
        _host.Clock.Advance(TimeSpan.FromMinutes(1));

        var stefan = await Joined(anna, party, "Stefan", "staff");

        var seen = await Party(stefan, party);
        Assert.Equal(["id", "kind", "members", "name", "plan"], seen.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("business", seen.GetProperty("kind").GetString());
        Assert.Equal(["Anna owner", "Stefan staff"], Members(seen));
        var mine = Assert.Single((await (await stefan.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("parties").EnumerateArray());
        Assert.Equal(["id", "kind", "name", "role"], mine.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(("business", "staff"), (mine.GetProperty("kind").GetString(), mine.GetProperty("role").GetString()));
    }

    // ---- The kind

    [Fact]
    public async Task A_party_is_a_household_unless_it_is_made_a_business()
    {
        var anna = await _host.SignedIn("Anna");
        var id = Guid.NewGuid();

        foreach (var body in new object[] { new { name = "Home" }, new { name = "Home", kind = (string?)null }, new { name = "Home", kind = "household" } })
        {
            Assert.Equal("household", Kind(await (await anna.PostAsJsonAsync(Parties, body)).Json(HttpStatusCode.Created)));
        }

        Assert.Equal("business", Kind(await (await anna.PostAsJsonAsync(Parties, new { id, name = "Bakery", kind = "business" })).Json(HttpStatusCode.Created)));

        // A late retry changes nothing.
        Assert.Equal("business", Kind(await (await anna.PostAsJsonAsync(Parties, new { id, name = "Bakery" })).Json(HttpStatusCode.OK)));
        Assert.Equal("business", Kind(await (await anna.PostAsJsonAsync(Parties, new { id, name = "Bakery", kind = "household" })).Json(HttpStatusCode.OK)));
    }

    [Fact]
    public async Task An_owner_changes_name_and_kind_together_or_one_of_them()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await Create(anna, "household");

        Assert.Equal("Home business", await Change(new { kind = "business" }));
        Assert.Equal("Bakery business", await Change(new { name = " Bakery " }));
        Assert.Equal("Home household", await Change(new { name = "Home", kind = "household" }));
        Assert.Equal("Cottage household", await Change(new { name = "Cottage", kind = (string?)null }));
        Assert.Equal("Cottage household", await Change(new { name = (string?)null, kind = "household" }));

        async Task<string> Change(object body)
        {
            var changed = await (await anna.PatchAsJsonAsync(party, body)).Json(HttpStatusCode.OK);
            Assert.Equal(changed.GetRawText(), (await Party(anna, party)).GetRawText());
            return $"{changed.GetProperty("name")} {Kind(changed)}";
        }
    }

    [Fact]
    public async Task A_business_with_staff_cannot_become_a_household()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await Create(anna, "business");
        var stefan = await Joined(anna, party, "Stefan", "staff");
        var forStaff = await Invite(anna, party, "staff");
        var forMembers = await Invite(anna, party, "member");
        var before = await Everything(anna, party);

        await (await anna.PatchAsJsonAsync(party, new { name = "Home", kind = "household" })).IsProblem(HttpStatusCode.Conflict, "has_staff");
        Assert.Equal(before, await Everything(anna, party)); // the name too

        // Without staff it can, and nobody becomes staff of it by an invitation from before.
        await SetRole(anna, party, stefan, "member");
        var second = await Invite(anna, party, "staff");
        forMembers = await Invite(anna, party, "member");
        Assert.Equal("household", Kind(await (await anna.PatchAsJsonAsync(party, new { kind = "household" })).Json(HttpStatusCode.OK)));
        var vera = await _host.SignedIn("Vera");
        foreach (var withdrawn in new[] { forStaff, second })
        {
            await (await vera.PostAsJsonAsync(Accept, new { token = Token(withdrawn) })).IsProblem(HttpStatusCode.NotFound, "invitation_invalid");
        }

        Assert.Equal(["Anna owner", "Stefan member", "Vera member"], Members(await Join(vera, forMembers)).Order());
    }

    [Fact]
    public async Task A_household_has_no_staff()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await Create(anna, "household");
        var boris = await Joined(anna, party, "Boris", "member");

        await (await anna.PostAsJsonAsync($"{party}/invitations", new { role = "staff" })).IsProblem(HttpStatusCode.Conflict, "not_a_business");
        await (await anna.PatchAsJsonAsync(await MemberPath(boris, party), new { role = "staff" })).IsProblem(HttpStatusCode.Conflict, "not_a_business");

        Assert.Equal(["Anna owner", "Boris member"], Members(await Party(anna, party)).Order());
        Assert.False(await _host.WithDatabase(db => db.Invitations.AnyAsync(i => i.Role == PartyRole.Staff)));
    }

    [Fact]
    public async Task Someone_becoming_staff_while_the_business_becomes_a_household_is_one_or_the_other()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        for (var round = 0; round < 10; round++)
        {
            var party = await Create(anna, "business");
            var invitation = await Invite(anna, party, "staff");

            await Task.WhenAll(
                anna.PatchAsJsonAsync(party, new { kind = "household" }),
                boris.PostAsJsonAsync(Accept, new { token = Token(invitation) }));

            var after = await Party(anna, party);
            Assert.Equal(Kind(after) == "business" ? 2 : 1, Members(after).Count());
        }
    }

    // ---- Roles and invitations

    [Fact]
    public async Task An_invitation_gives_the_role_it_was_made_for_and_says_so_first()
    {
        var anna = await _host.SignedIn("Anna");
        var stefan = await _host.SignedIn("Stefan");
        var party = await Create(anna, "business");
        var forStaff = await Invite(anna, party, "staff");
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        var forMembers = await Invite(anna, party, "member");
        Assert.Equal(["staff", "member"], new[] { forStaff, forMembers }.Select(Role));
        Assert.Equal(["staff", "member"], (await (await anna.GetAsync($"{party}/invitations")).Json(HttpStatusCode.OK)).EnumerateArray().Select(Role));

        var preview = await (await stefan.PostAsJsonAsync(Look, new { token = Token(forStaff) })).Json(HttpStatusCode.OK);
        Assert.Equal(["invitedBy=Anna", "partyKind=business", "partyName=Home", "role=staff"], preview.EnumerateObject().Select(p => $"{p.Name}={p.Value}").Order());
        Assert.Equal(["Anna owner", "Stefan staff"], Members(await Join(stefan, forStaff)).Order());

        // Whoever is in the party already keeps the role, in both directions.
        Assert.Equal(["Anna owner", "Stefan staff"], Members(await Join(stefan, forMembers)).Order());
        Assert.Equal(["Anna owner", "Stefan staff"], Members(await Join(anna, forStaff)).Order());
    }

    [Fact]
    public async Task Staff_never_count_as_the_owner_a_business_needs()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await Create(anna, "business");
        var stefan = await Joined(anna, party, "Stefan", "staff");
        var annaPath = await MemberPath(anna, party);

        foreach (var role in new[] { "member", "staff" })
        {
            await (await anna.PatchAsJsonAsync(annaPath, new { role })).IsProblem(HttpStatusCode.Conflict, "last_owner");
        }

        await (await anna.DeleteAsync(annaPath)).IsProblem(HttpStatusCode.Conflict, "last_owner");
        await (await anna.DeleteAsync(Me)).IsProblem(HttpStatusCode.Conflict, "last_owner");

        // With another owner all of it works, and staff can become anything.
        Assert.Equal(["Anna owner", "Stefan owner"], (await SetRole(anna, party, stefan, "owner")).Order());
        Assert.Equal(["Anna staff", "Stefan owner"], (await SetRole(stefan, party, anna, "staff")).Order());
        await (await anna.PatchAsJsonAsync(annaPath, new { role = "owner" })).IsProblem(HttpStatusCode.Forbidden, "owner_only");
        await (await stefan.DeleteAsync(await MemberPath(stefan, party))).IsProblem(HttpStatusCode.Conflict, "last_owner");
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(annaPath)).StatusCode);
    }

    [Fact]
    public async Task Someone_made_staff_cannot_leave_and_come_back_as_a_member()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var party = await Create(anna, "business");
        var forMembers = await Invite(anna, party, "member");
        var forStaff = await Invite(anna, party, "staff");
        await Join(boris, forMembers);
        await SetRole(anna, party, boris, "staff");

        Assert.Equal(HttpStatusCode.NoContent, (await boris.DeleteAsync(await MemberPath(boris, party))).StatusCode);

        await (await boris.PostAsJsonAsync(Accept, new { token = Token(forMembers) })).IsProblem(HttpStatusCode.NotFound, "invitation_invalid");
        Assert.Equal(["Anna owner", "Boris staff"], Members(await Join(boris, forStaff)).Order());

        // Said again to someone who is staff already, it withdraws nothing.
        var another = await Invite(anna, party, "member");
        await SetRole(anna, party, boris, "staff");
        await Join(await _host.SignedIn("Vera"), another);
    }

    [Theory]
    [InlineData("POST", "", """{"name":"Home","kind":"Business"}""")]
    [InlineData("POST", "", """{"name":"Home","kind":""}""")]
    [InlineData("POST", "", """{"name":"Home","kind":1}""")]
    [InlineData("PATCH", "{p}", """{"kind":"shop"}""")]
    [InlineData("PATCH", "{p}", """{"name":"Shop","kind":"shop"}""")]
    [InlineData("PATCH", "{p}", """{"name":"","kind":"household"}""")]
    [InlineData("PATCH", "{p}", """{"name":null,"kind":null}""")]
    [InlineData("PATCH", "{p}", "{}")]
    [InlineData("PATCH", "{p}/members/{v}", """{"role":"Staff"}""")]
    [InlineData("PATCH", "{p}/members/{v}", """{"role":2}""")]
    [InlineData("POST", "{p}/invitations", """{"role":"owner"}""")]
    [InlineData("POST", "{p}/invitations", """{"role":"Staff"}""")]
    [InlineData("POST", "{p}/invitations", """{"role":2}""")]
    [InlineData("POST", "{p}/invitations", "[")]
    public async Task A_malformed_body_is_400_and_changes_nothing(string method, string path, string body)
    {
        var anna = await _host.SignedIn("Anna");
        var party = await Create(anna, "business");
        var vera = await Joined(anna, party, "Vera", "member");
        var before = await Everything(anna, party);
        path = path.Length == 0 ? Parties : path.Replace("{p}", party).Replace("{v}", $"{await AccountId(vera)}");

        using var response = await anna.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

        await response.IsProblem(HttpStatusCode.BadRequest, "invalid");
        Assert.Equal(before, await Everything(anna, party));
    }

    // ---- Accounts from before

    [Fact]
    public async Task Accounts_from_before_there_were_kinds_go_on_as_households()
    {
        var (anna, boris, home, list, invitation) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var expires = _host.Clock.GetUtcNow().AddDays(3).ToUnixTimeMilliseconds();
        await using (var db = new AccountsDbContext(
            new DbContextOptionsBuilder<AccountsDbContext>().UseSqlite($"Data Source={_host.DatabasePath}").Options))
        {
            await db.GetService<IMigrator>().MigrateAsync("PartyPlan");
            foreach (var (id, name) in new[] { (anna, "Anna"), (boris, "Boris") })
            {
                await db.Database.ExecuteSqlAsync($"INSERT INTO accounts (id, provider, subject, display_name, created_at) VALUES ({id}, 'test', {name}, {name}, 1)");
            }

            await db.Database.ExecuteSqlAsync($"INSERT INTO parties (id, name, created_at, plan) VALUES ({home}, 'Home', 1, 'Paid')");
            await db.Database.ExecuteSqlAsync($"INSERT INTO members (party_id, account_id, role, joined_at) VALUES ({home}, {anna}, 'Owner', 1), ({home}, {boris}, 'Member', 2)");
            await db.Database.ExecuteSqlAsync($"INSERT INTO documents (id, party_id, kind, name, access, feeds_inventory, ended, created_at) VALUES ({list}, {home}, 'List', 'Weekly', 'Members', 1, 0, 1)");
            await db.Database.ExecuteSqlAsync($"INSERT INTO invitations (id, party_id, invited_by, token_hash, expires_at, uses_left) VALUES ({invitation}, {home}, {anna}, {SecretHash("old-token")}, {expires}, 5)");
        }

        var browser = await _host.SignedIn("Anna");
        var party = await Party(browser, $"{Parties}/{home}");
        Assert.Equal(("Home", "household", "paid"), (party.GetProperty("name").GetString(), Kind(party), party.GetProperty("plan").GetString()));
        Assert.Equal(["Anna owner", "Boris member"], Members(party));
        Assert.Equal(anna, await AccountId(browser));
        Assert.Equal(list, Assert.Single((await (await browser.GetAsync($"{Parties}/{home}/documents")).Json(HttpStatusCode.OK)).EnumerateArray()).GetProperty("id").GetGuid());

        // An invitation sent before still makes a member, and the household can become a business.
        Assert.Equal("member", Role(Assert.Single((await (await browser.GetAsync($"{Parties}/{home}/invitations")).Json(HttpStatusCode.OK)).EnumerateArray())));
        var vera = await _host.SignedIn("Vera");
        Assert.Contains("Vera member", Members(await (await vera.PostAsJsonAsync(Accept, new { token = "old-token" })).Json(HttpStatusCode.OK)));
        Assert.Equal("business", Kind(await (await browser.PatchAsJsonAsync($"{Parties}/{home}", new { kind = "business" })).Json(HttpStatusCode.OK)));
        Assert.Contains("Vera staff", await SetRole(browser, $"{Parties}/{home}", vera, "staff"));

        static string SecretHash(string token) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    // ---- Helpers

    private static async Task<string> Create(HttpClient owner, string kind) =>
        $"{Parties}/{(await (await owner.PostAsJsonAsync(Parties, new { name = "Home", kind })).Json(HttpStatusCode.Created)).GetProperty("id")}";

    private static async Task<JsonElement> Invite(HttpClient owner, string party, string role) =>
        await (await owner.PostAsJsonAsync($"{party}/invitations", new { role })).Json(HttpStatusCode.Created);

    private static async Task<JsonElement> Join(HttpClient guest, JsonElement invitation) =>
        await (await guest.PostAsJsonAsync(Accept, new { token = Token(invitation) })).Json(HttpStatusCode.OK);

    /// <summary>Someone new in the party, by an invitation that is gone afterwards.</summary>
    private async Task<HttpClient> Joined(HttpClient owner, string party, string name, string role)
    {
        var browser = await _host.SignedIn(name);
        var invitation = await Invite(owner, party, role);
        await Join(browser, invitation);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{party}/invitations/{invitation.GetProperty("id")}")).StatusCode);
        return browser;
    }

    private static async Task<IEnumerable<string>> SetRole(HttpClient owner, string party, HttpClient member, string role) =>
        Members(await (await owner.PatchAsJsonAsync(await MemberPath(member, party), new { role })).Json(HttpStatusCode.OK));

    private static async Task<JsonElement> Party(HttpClient browser, string party) => await (await browser.GetAsync(party)).Json(HttpStatusCode.OK);

    /// <summary>The party with its documents and invitations as its owner sees them.</summary>
    private static async Task<string> Everything(HttpClient owner, string party) => string.Join('\n',
        (await Party(owner, party)).GetRawText(),
        await owner.GetStringAsync($"{party}/documents"),
        await owner.GetStringAsync($"{party}/invitations"));

    private static async Task<Guid> AccountId(HttpClient browser) =>
        (await (await browser.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("id").GetGuid();

    private static async Task<string> MemberPath(HttpClient browser, string party) => $"{party}/members/{await AccountId(browser)}";

    private static string Token(JsonElement invitation) => invitation.GetProperty("token").GetString()!;

    private static string? Kind(JsonElement party) => party.GetProperty("kind").GetString();

    private static string? Role(JsonElement invitation) => invitation.GetProperty("role").GetString();

    private static IEnumerable<string> Members(JsonElement party) => party.GetProperty("members").EnumerateArray()
        .Select(m => $"{m.GetProperty("displayName").GetString()} {m.GetProperty("role").GetString()}");
}
