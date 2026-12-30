using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Checkme.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Checkme.Gateway.Tests;

/// <summary>CM-092: members, roles and invitations of docs/accounts-v1.md, every status of each call.</summary>
public sealed class MembersAndInvitationsTests : IDisposable
{
    private const string Me = "/accounts/v1/me";
    private const string Parties = "/accounts/v1/parties";
    private const string Look = "/accounts/v1/invitations/look";
    private const string Accept = "/accounts/v1/invitations/accept";
    private readonly AccountsHost _host = new();

    public void Dispose() => _host.Dispose();

    // ---- Invitations: owner's side

    [Fact]
    public async Task An_owner_invites_and_sees_the_open_invitations_without_their_tokens()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);

        using var response = await anna.PostAsync($"{party}/invitations", null);
        var first = await response.Json(HttpStatusCode.Created);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(["expiresAt", "id", "role", "token", "usesLeft"], first.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(_host.Clock.GetUtcNow().AddDays(7), first.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(20, first.GetProperty("usesLeft").GetInt32());

        _host.Clock.Advance(TimeSpan.FromMinutes(1.00001)); // not a whole millisecond
        var second = await Invite(anna, party);
        Assert.NotEqual(first.GetProperty("token").GetString(), second.GetProperty("token").GetString());

        var open = (await (await anna.GetAsync($"{party}/invitations")).Json(HttpStatusCode.OK)).EnumerateArray().ToList();
        Assert.Equal([Id(first), Id(second)], open.Select(Id));
        Assert.All(open, i => Assert.Equal(["expiresAt", "id", "role", "usesLeft"], i.EnumerateObject().Select(p => p.Name).Order()));
        Assert.Equal(second.GetProperty("expiresAt").GetDateTimeOffset(), open[1].GetProperty("expiresAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Only_open_invitations_are_listed_and_can_be_withdrawn()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var expired = await Invite(anna, party);
        _host.Clock.Advance(TimeSpan.FromDays(6));
        var usedUp = await Invite(anna, party);
        await SetUsesLeft(usedUp, 0);
        var withdrawn = await Invite(anna, party);
        var open = await Invite(anna, party);
        _host.Clock.Advance(TimeSpan.FromDays(1));

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{party}/invitations/{Id(withdrawn)}")).StatusCode);

        var listed = await (await anna.GetAsync($"{party}/invitations")).Json(HttpStatusCode.OK);
        Assert.Equal(Id(open), Id(Assert.Single(listed.EnumerateArray())));
        foreach (var id in new[] { Id(expired), Id(usedUp), Id(withdrawn), Guid.NewGuid() })
        {
            await (await anna.DeleteAsync($"{party}/invitations/{id}")).IsProblem(HttpStatusCode.NotFound, "not_found");
        }
    }

    [Fact]
    public async Task Inviting_is_for_owners_and_a_party_of_others_is_404()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var party = await CreateParty(anna);
        var invitation = await Invite(anna, party);

        await RefusedForBoris(HttpStatusCode.NotFound, "not_found");
        await Join(boris, invitation);
        await RefusedForBoris(HttpStatusCode.Forbidden, "owner_only");

        // An owner of one party has no say over the invitations of another.
        var other = await CreateParty(boris);
        await (await boris.DeleteAsync($"{other}/invitations/{Id(invitation)}")).IsProblem(HttpStatusCode.NotFound, "not_found");
        Assert.Equal(1, await _host.WithDatabase(db => db.Invitations.CountAsync()));

        async Task RefusedForBoris(HttpStatusCode status, string code)
        {
            await (await boris.PostAsync($"{party}/invitations", null)).IsProblem(status, code);
            await (await boris.GetAsync($"{party}/invitations")).IsProblem(status, code);
            await (await boris.DeleteAsync($"{party}/invitations/{Id(invitation)}")).IsProblem(status, code);
        }
    }

    // ---- Invitations: guest's side

    [Fact]
    public async Task Someone_invited_looks_first_and_then_joins_as_a_member()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var party = await CreateParty(anna);
        var invitation = await Invite(anna, party);

        var preview = await (await boris.PostAsJsonAsync(Look, new { token = Token(invitation) })).Json(HttpStatusCode.OK);
        Assert.Equal(["invitedBy=Anna", "partyKind=household", "partyName=Home", "role=member"], preview.EnumerateObject().Select(p => $"{p.Name}={p.Value}").Order());
        await (await boris.GetAsync(party)).IsProblem(HttpStatusCode.NotFound, "not_found");

        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        var joined = await Join(boris, invitation);
        Assert.Equal(["Anna owner", "Boris member"], Members(joined));
        Assert.Equal(["Anna owner", "Boris member"], Members(await (await boris.GetAsync(party)).Json(HttpStatusCode.OK)));
        Assert.Equal(19, await UsesLeft(invitation));

        // Again, and by the owner: nobody's role changes and no use is counted.
        Assert.Equal(["Anna owner", "Boris member"], Members(await Join(boris, invitation)));
        Assert.Equal(["Anna owner", "Boris member"], Members(await Join(anna, invitation)));
        Assert.Equal(19, await UsesLeft(invitation));
    }

    [Fact]
    public async Task An_expired_used_up_withdrawn_or_unknown_token_gets_the_same_answer()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var party = await CreateParty(anna);
        var expired = await Invite(anna, party);
        _host.Clock.Advance(TimeSpan.FromDays(1));
        var usedUp = await Invite(anna, party);
        await SetUsesLeft(usedUp, 1);
        await Join(await _host.SignedIn("Vera"), usedUp);
        var withdrawn = await Invite(anna, party);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{party}/invitations/{Id(withdrawn)}")).StatusCode);

        _host.Clock.Advance(TimeSpan.FromDays(6) - TimeSpan.FromMilliseconds(1));
        Assert.Equal(HttpStatusCode.OK, (await boris.PostAsJsonAsync(Look, new { token = Token(expired) })).StatusCode);
        _host.Clock.Advance(TimeSpan.FromMilliseconds(1));

        var answers = new HashSet<string>();
        foreach (var token in new[] { Token(expired), Token(usedUp), Token(withdrawn), "made-up", "" })
        {
            foreach (var call in new[] { Look, Accept })
            {
                using var response = await boris.PostAsJsonAsync(call, new { token });
                await response.IsProblem(HttpStatusCode.NotFound, "invitation_invalid");
                var problem = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(await response.Content.ReadAsStringAsync())!;
                problem.Remove("traceId"); // differs for every request
                answers.Add(JsonSerializer.Serialize(problem));
            }
        }

        Assert.Single(answers);
        await (await boris.GetAsync(party)).IsProblem(HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Twenty_accepts_at_once_with_5_uses_left_admit_5()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var invitation = await Invite(anna, party);
        await SetUsesLeft(invitation, 5);
        var guests = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => _host.SignedIn($"Guest {i}")));

        var responses = await Task.WhenAll(guests.Select(g => g.PostAsJsonAsync(Accept, new { token = Token(invitation) })));

        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        foreach (var refused in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
        {
            await refused.IsProblem(HttpStatusCode.NotFound, "invitation_invalid");
        }

        Assert.Equal(0, await UsesLeft(invitation));
        Assert.Equal(6, Members(await (await anna.GetAsync(party)).Json(HttpStatusCode.OK)).Count());

        // Someone let in who sends the request again is not told that the invitation is used up.
        for (var i = 0; i < guests.Length; i++)
        {
            using var again = await guests[i].PostAsJsonAsync(Accept, new { token = Token(invitation) });
            Assert.Equal(responses[i].StatusCode, again.StatusCode);
        }
    }

    [Fact]
    public async Task One_person_accepting_many_times_at_once_uses_one_up()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var invitation = await Invite(anna, await CreateParty(anna));

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => boris.PostAsJsonAsync(Accept, new { token = Token(invitation) })));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(19, await UsesLeft(invitation));
    }

    [Fact]
    public async Task The_database_holds_no_invitation_token()
    {
        var anna = await _host.SignedIn("Anna");
        var token = Token(await Invite(anna, await CreateParty(anna)));

        await _host.WithDatabase(db => db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE)"));
        SqliteConnection.ClearAllPools();
        var bytes = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(_host.DatabasePath));

        Assert.Contains("invitations", bytes);
        Assert.DoesNotContain(token, bytes);
    }

    // ---- Members

    [Fact]
    public async Task An_owner_changes_roles_and_the_last_owner_cannot_step_down()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var party = await CreateParty(anna);
        var annaPath = await MemberPath(anna, party);
        var borisPath = await MemberPath(boris, party);
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        await Join(boris, await Invite(anna, party));

        await (await anna.PatchAsJsonAsync(annaPath, new { role = "member" })).IsProblem(HttpStatusCode.Conflict, "last_owner");
        Assert.Equal(["Anna owner", "Boris member"], await SetRole(anna, annaPath, "owner"));

        Assert.Equal(["Anna owner", "Boris owner"], await SetRole(anna, borisPath, "owner"));
        Assert.Equal(HttpStatusCode.OK, (await boris.PatchAsJsonAsync(party, new { name = "Cottage" })).StatusCode);

        // With a second owner the first one can step down, and is a member from the next call on.
        Assert.Equal(["Anna member", "Boris owner"], await SetRole(anna, annaPath, "member"));
        await (await anna.PatchAsJsonAsync(annaPath, new { role = "owner" })).IsProblem(HttpStatusCode.Forbidden, "owner_only");
        await (await boris.PatchAsJsonAsync(borisPath, new { role = "member" })).IsProblem(HttpStatusCode.Conflict, "last_owner");
    }

    [Fact]
    public async Task The_last_owner_cannot_leave_and_anyone_else_can()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var party = await CreateParty(anna);
        var annaPath = await MemberPath(anna, party);
        var borisPath = await MemberPath(boris, party);

        await (await anna.DeleteAsync(annaPath)).IsProblem(HttpStatusCode.Conflict, "last_owner");
        var invitation = await Invite(anna, party);
        await Join(boris, invitation);
        await (await anna.DeleteAsync(annaPath)).IsProblem(HttpStatusCode.Conflict, "last_owner");

        Assert.Equal(HttpStatusCode.NoContent, (await boris.DeleteAsync(borisPath)).StatusCode);
        await (await boris.GetAsync(party)).IsProblem(HttpStatusCode.NotFound, "not_found");

        // Leaving withdraws nothing: the invitation still works. An owner beside another owner can leave too.
        await Join(boris, invitation);
        await SetRole(anna, borisPath, "owner");
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(annaPath)).StatusCode);
        Assert.Equal(["Boris owner"], Members(await (await boris.GetAsync(party)).Json(HttpStatusCode.OK)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_owners_going_at_once_leave_one_behind(bool leave)
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        for (var round = 0; round < 10; round++)
        {
            var party = await CreateParty(anna);
            var annaPath = await MemberPath(anna, party);
            var borisPath = await MemberPath(boris, party);
            await Join(boris, await Invite(anna, party));
            await SetRole(anna, borisPath, "owner");

            var responses = await Task.WhenAll(Go(anna, annaPath), Go(boris, borisPath));

            Assert.Single(responses, r => r.IsSuccessStatusCode);
            await Assert.Single(responses, r => !r.IsSuccessStatusCode).IsProblem(HttpStatusCode.Conflict, "last_owner");
        }

        Assert.Equal(10, await _host.WithDatabase(db => db.Members.CountAsync(m => m.Role == PartyRole.Owner)));

        Task<HttpResponseMessage> Go(HttpClient browser, string path) =>
            leave ? browser.DeleteAsync(path) : browser.PatchAsJsonAsync(path, new { role = "member" });
    }

    [Fact]
    public async Task A_removed_members_next_call_is_refused_and_the_old_invitation_does_not_let_them_back_in()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var party = await CreateParty(anna);
        var other = await CreateParty(anna);
        var otherInvitation = await Invite(anna, other);
        var invitation = await Invite(anna, party);
        await Join(boris, invitation);
        var borisPath = await MemberPath(boris, party);
        await SetRole(anna, borisPath, "owner");
        Assert.Equal(HttpStatusCode.OK, (await boris.GetAsync(party)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(borisPath)).StatusCode);

        await (await boris.GetAsync(party)).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await boris.PatchAsJsonAsync(party, new { name = "Mine" })).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await boris.PostAsync($"{party}/invitations", null)).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await boris.PatchAsJsonAsync(borisPath, new { role = "owner" })).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await boris.DeleteAsync(borisPath)).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await boris.PostAsJsonAsync(Accept, new { token = Token(invitation) })).IsProblem(HttpStatusCode.NotFound, "invitation_invalid");
        Assert.Empty((await (await boris.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("parties").EnumerateArray());

        // The session itself goes on, other parties keep their invitations, and a new invitation lets Boris back in.
        await Join(boris, otherInvitation);
        await Join(boris, await Invite(anna, party));
        await (await anna.DeleteAsync($"{Parties}/{Guid.NewGuid()}/members/{Guid.NewGuid()}")).IsProblem(HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task A_member_manages_only_themselves_and_unknown_members_are_404()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var vera = await _host.SignedIn("Vera");
        var party = await CreateParty(anna);
        var invitation = await Invite(anna, party);
        await Join(boris, invitation);
        await Join(vera, invitation);
        var annaPath = await MemberPath(anna, party);
        var borisPath = await MemberPath(boris, party);
        var veraPath = await MemberPath(vera, party);

        foreach (var path in new[] { annaPath, veraPath })
        {
            await (await boris.DeleteAsync(path)).IsProblem(HttpStatusCode.Forbidden, "owner_only");
            await (await boris.PatchAsJsonAsync(path, new { role = "member" })).IsProblem(HttpStatusCode.Forbidden, "owner_only");
        }

        await (await boris.PatchAsJsonAsync(borisPath, new { role = "owner" })).IsProblem(HttpStatusCode.Forbidden, "owner_only");

        var stranger = await _host.SignedIn("Mallory");
        await (await stranger.DeleteAsync(borisPath)).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await stranger.PatchAsJsonAsync(borisPath, new { role = "owner" })).IsProblem(HttpStatusCode.NotFound, "not_found");
        foreach (var unknown in new[] { $"{party}/members/{Guid.NewGuid()}", await MemberPath(stranger, party) })
        {
            await (await anna.DeleteAsync(unknown)).IsProblem(HttpStatusCode.NotFound, "not_found");
            await (await anna.PatchAsJsonAsync(unknown, new { role = "owner" })).IsProblem(HttpStatusCode.NotFound, "not_found");
        }

        Assert.Equal(3, Members(await (await anna.GetAsync(party)).Json(HttpStatusCode.OK)).Count());
    }

    // ---- For all of them

    [Fact]
    public async Task Without_a_session_every_call_is_401()
    {
        var browser = _host.Browser();
        var party = $"{Parties}/{Guid.NewGuid()}";
        var member = $"{party}/members/{Guid.NewGuid()}";

        foreach (var response in new[]
                 {
                     await browser.PatchAsJsonAsync(member, new { role = "owner" }),
                     await browser.DeleteAsync(member),
                     await browser.PostAsync($"{party}/invitations", null),
                     await browser.GetAsync($"{party}/invitations"),
                     await browser.DeleteAsync($"{party}/invitations/{Guid.NewGuid()}"),
                     await browser.PostAsJsonAsync(Look, new { token = "made-up" }),
                     await browser.PostAsJsonAsync(Accept, new { token = "made-up" }),
                 })
        {
            await response.IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://evil.example")]
    public async Task A_changing_call_from_elsewhere_is_refused_and_changes_nothing(string? origin)
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var invitation = await Invite(anna, party);
        var foreign = _host.Browser(origin);
        using var signIn = await AccountsHost.SignIn(_host.Browser(), "Boris");
        foreign.DefaultRequestHeaders.Add("Cookie", $"gateway-session={signIn.Token()}");
        var member = await MemberPath(anna, party);

        foreach (var response in new[]
                 {
                     await foreign.PatchAsJsonAsync(member, new { role = "member" }),
                     await foreign.DeleteAsync(member),
                     await foreign.PostAsync($"{party}/invitations", null),
                     await foreign.DeleteAsync($"{party}/invitations/{Id(invitation)}"),
                     await foreign.PostAsJsonAsync(Look, new { token = Token(invitation) }),
                     await foreign.PostAsJsonAsync(Accept, new { token = Token(invitation) }),
                 })
        {
            await response.IsProblem(HttpStatusCode.Forbidden, "bad_origin");
        }

        Assert.Equal(20, await UsesLeft(invitation));
        Assert.Equal(["Anna owner"], Members(await (await anna.GetAsync(party)).Json(HttpStatusCode.OK)));
    }

    [Theory]
    [InlineData("PATCH", "{}")]
    [InlineData("PATCH", """{"role":null}""")]
    [InlineData("PATCH", """{"role":"admin"}""")]
    [InlineData("PATCH", """{"role":"Owner"}""")]
    [InlineData("PATCH", """{"role":1}""")]
    [InlineData("PATCH", "")]
    [InlineData(Look, "{}")]
    [InlineData(Look, """{"token":5}""")]
    [InlineData(Accept, """{"token":null}""")]
    [InlineData(Accept, """{"token":"\ud800"}""")]
    [InlineData(Accept, "[1")]
    public async Task A_malformed_body_is_400(string call, string body)
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        using var request = call == "PATCH"
            ? new HttpRequestMessage(HttpMethod.Patch, await MemberPath(anna, party))
            : new HttpRequestMessage(HttpMethod.Post, call);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await anna.SendAsync(request);

        await response.IsProblem(HttpStatusCode.BadRequest, "invalid");
    }

    [Fact]
    public async Task Invitation_calls_are_limited_per_address()
    {
        using var host = new AccountsHost(("Accounts:RateLimit:PermitLimit", "3"));
        var guesser = await host.SignedIn("Mallory"); // the first of three
        for (var i = 0; i < 2; i++)
        {
            await (await guesser.PostAsJsonAsync(Look, new { token = $"guess {i}" })).IsProblem(HttpStatusCode.NotFound, "invitation_invalid");
        }

        var party = $"{Parties}/{Guid.NewGuid()}";
        foreach (var refused in new[]
                 {
                     await guesser.PostAsJsonAsync(Look, new { token = "guess" }),
                     await guesser.PostAsJsonAsync(Accept, new { token = "guess" }),
                     await guesser.PostAsync($"{party}/invitations", null),
                     await guesser.GetAsync($"{party}/invitations"),
                     await guesser.DeleteAsync($"{party}/invitations/{Guid.NewGuid()}"),
                 })
        {
            await refused.IsProblem(HttpStatusCode.TooManyRequests, "rate_limited");
            Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        }

        Assert.Equal(HttpStatusCode.OK, (await guesser.GetAsync(Me)).StatusCode);
    }

    // ---- Helpers

    /// <summary>The path of a new party named "Home".</summary>
    private static async Task<string> CreateParty(HttpClient owner)
    {
        var party = await (await owner.PostAsJsonAsync(Parties, new { name = "Home" })).Json(HttpStatusCode.Created);
        return $"{Parties}/{Id(party)}";
    }

    private static async Task<JsonElement> Invite(HttpClient owner, string party) =>
        await (await owner.PostAsync($"{party}/invitations", null)).Json(HttpStatusCode.Created);

    private static async Task<JsonElement> Join(HttpClient guest, JsonElement invitation) =>
        await (await guest.PostAsJsonAsync(Accept, new { token = Token(invitation) })).Json(HttpStatusCode.OK);

    private static async Task<IEnumerable<string>> SetRole(HttpClient owner, string member, string role) =>
        Members(await (await owner.PatchAsJsonAsync(member, new { role })).Json(HttpStatusCode.OK));

    /// <summary>The path of this browser's account as a member of <paramref name="party"/>, be it one or not.</summary>
    private static async Task<string> MemberPath(HttpClient browser, string party) =>
        $"{party}/members/{Id(await (await browser.GetAsync(Me)).Json(HttpStatusCode.OK))}";

    private static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();

    private static string Token(JsonElement invitation) => invitation.GetProperty("token").GetString()!;

    private static IEnumerable<string> Members(JsonElement party) => party.GetProperty("members").EnumerateArray()
        .Select(m => $"{m.GetProperty("displayName").GetString()} {m.GetProperty("role").GetString()}");

    private Task<int> UsesLeft(JsonElement invitation)
    {
        var id = Id(invitation);
        return _host.WithDatabase(db => db.Invitations.Where(i => i.Id == id).Select(i => i.UsesLeft).SingleAsync());
    }

    private Task SetUsesLeft(JsonElement invitation, int uses)
    {
        var id = Id(invitation);
        return _host.WithDatabase(db => db.Invitations.Where(i => i.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.UsesLeft, uses)));
    }
}
