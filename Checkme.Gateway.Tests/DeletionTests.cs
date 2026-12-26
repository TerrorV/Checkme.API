using System.Net;
using System.Net.Http.Json;
using Checkme.Accounts;
using Microsoft.EntityFrameworkCore;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>CM-094: deleting a party and an account (docs/accounts-v1.md).</summary>
public sealed class DeletionTests : IDisposable
{
    private const string Me = "/accounts/v1/me";
    private readonly AccountsHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task An_owner_deletes_a_party_with_all_it_has()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var (party, other) = (await CreateParty(anna), await CreateParty(anna));
        await Join(anna, boris, party);
        var (list, kept) = (Guid.NewGuid(), Guid.NewGuid());
        await (await Put(anna, party, list, new { kind = "list", name = "Secret plans", access = "link", feedsInventory = true })).Json(HttpStatusCode.Created);
        await (await Put(anna, other, kept, new { kind = "list", name = "Weekly", access = "link", feedsInventory = true })).Json(HttpStatusCode.Created);
        var token = (await (await anna.PostAsync($"{party}/invitations", null)).Json(HttpStatusCode.Created)).GetProperty("token").GetString();

        await (await _host.Browser().DeleteAsync(party)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await (await _host.SignedIn("Mallory")).DeleteAsync(party)).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await boris.DeleteAsync(party)).IsProblem(HttpStatusCode.Forbidden, "owner_only");
        await (await anna.GetAsync(party)).Json(HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(party)).StatusCode);

        foreach (var member in new[] { anna, boris })
        {
            await (await member.DeleteAsync(party)).IsProblem(HttpStatusCode.NotFound, "not_found");
            await (await member.GetAsync(party)).IsProblem(HttpStatusCode.NotFound, "not_found");
            await (await member.GetAsync($"{party}/documents")).IsProblem(HttpStatusCode.NotFound, "not_found");
            await (await member.PostAsJsonAsync("/accounts/v1/invitations/accept", new { token })).IsProblem(HttpStatusCode.NotFound, "invitation_invalid");
        }

        // The list stays closed, also for a party that would take it over; its name is forgotten.
        await (await _host.Browser().GetAsync($"/api/v2/lists/{list}")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await Put(anna, other, list, new { kind = "list", name = "Mine", access = "link", feedsInventory = false })).IsProblem(HttpStatusCode.Conflict, "other_party");
        Assert.Equal("", await _host.WithDatabase(db => db.Documents.Where(d => d.Id == list).Select(d => d.Name).SingleAsync()));
        Assert.Equal("Weekly", (await (await anna.GetAsync($"{other}/documents")).Json(HttpStatusCode.OK))[0].GetProperty("name").GetString());
        Assert.False((await (await anna.GetAsync($"{other}/documents")).Json(HttpStatusCode.OK))[0].GetProperty("ended").GetBoolean());
    }

    [Fact]
    public async Task The_id_of_a_deleted_party_is_never_given_out_again()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var id = party.Split('/')[^1];
        await anna.DeleteAsync(party);

        foreach (var browser in new[] { anna, await _host.SignedIn("Mallory") })
        {
            await (await browser.PostAsJsonAsync("/accounts/v1/parties", new { id, name = "Again" })).IsProblem(HttpStatusCode.Conflict, "party_exists");
        }
    }

    [Fact]
    public async Task Deleting_an_account_removes_it_everywhere_and_the_parties_it_has_alone()
    {
        var anna = await _host.SignedIn("Anna");
        var phone = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var (alone, shared, coOwned) = (await CreateParty(anna), await CreateParty(boris), await CreateParty(anna));
        await Join(boris, anna, shared);
        await Join(anna, boris, coOwned);
        var borisId = (await (await boris.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("id").GetGuid();
        await (await anna.PatchAsJsonAsync($"{coOwned}/members/{borisId}", new { role = "owner" })).Json(HttpStatusCode.OK);
        var token = (await (await anna.PostAsync($"{coOwned}/invitations", null)).Json(HttpStatusCode.Created)).GetProperty("token").GetString();
        var list = Guid.NewGuid();
        await (await Put(anna, alone, list, new { kind = "list", name = "Weekly", access = "link", feedsInventory = false })).Json(HttpStatusCode.Created);
        var before = (await (await anna.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("id").GetGuid();

        using var deleted = await anna.DeleteAsync(Me);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.StartsWith("gateway-session=;", deleted.SetCookie());
        await (await anna.GetAsync(Me)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await phone.GetAsync(Me)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await _host.Browser().GetAsync($"/api/v2/lists/{list}")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await boris.PostAsJsonAsync("/accounts/v1/invitations/look", new { token })).IsProblem(HttpStatusCode.NotFound, "invitation_invalid");
        foreach (var party in new[] { shared, coOwned })
        {
            var member = Assert.Single((await (await boris.GetAsync(party)).Json(HttpStatusCode.OK)).GetProperty("members").EnumerateArray());
            Assert.Equal(borisId, member.GetProperty("accountId").GetGuid());
        }

        Assert.Equal(1, await _host.WithDatabase(db => db.DeletedParties.CountAsync()));
        Assert.Equal(2, await _host.WithDatabase(db => db.Parties.CountAsync()));
        Assert.Equal(0, await _host.WithDatabase(db => db.Accounts.CountAsync(a => a.Id == before)));

        // Signing in again is a new person.
        var me = await (await (await _host.SignedIn("Anna")).GetAsync(Me)).Json(HttpStatusCode.OK);
        Assert.NotEqual(before, me.GetProperty("id").GetGuid());
        Assert.Empty(me.GetProperty("parties").EnumerateArray());
        Assert.DoesNotContain(_host.Log.Entries, entry => entry.StartsWith("Information Checkme.Gateway") && entry.Contains("Anna"));
    }

    [Fact]
    public async Task The_only_owner_of_a_party_with_others_cannot_go_and_nothing_is_deleted()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var (alone, party) = (await CreateParty(anna), await CreateParty(anna));
        await Join(anna, boris, party);

        await (await anna.DeleteAsync(Me)).IsProblem(HttpStatusCode.Conflict, "last_owner");

        await (await anna.GetAsync(alone)).Json(HttpStatusCode.OK);
        await (await anna.GetAsync(party)).Json(HttpStatusCode.OK);

        // Not the owner: free to go.
        Assert.Equal(HttpStatusCode.NoContent, (await boris.DeleteAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Me)).StatusCode);
        Assert.Equal(0, await _host.WithDatabase(async db => await db.Parties.CountAsync() + await db.Members.CountAsync() + await db.Sessions.CountAsync()));
    }

    [Fact]
    public async Task Of_two_owners_deleting_their_accounts_at_once_one_stays_with_the_members()
    {
        for (var round = 0; round < 10; round++)
        {
            var anna = await _host.SignedIn($"Anna {round}");
            var boris = await _host.SignedIn($"Boris {round}");
            var vera = await _host.SignedIn($"Vera {round}");
            var party = await CreateParty(anna);
            await Join(anna, boris, party);
            await Join(anna, vera, party);
            var borisId = (await (await boris.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("id");
            await (await anna.PatchAsJsonAsync($"{party}/members/{borisId}", new { role = "owner" })).Json(HttpStatusCode.OK);

            var answers = await Task.WhenAll(anna.DeleteAsync(Me), boris.DeleteAsync(Me));

            Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], answers.Select(answer => answer.StatusCode).Order());
            var members = (await (await vera.GetAsync(party)).Json(HttpStatusCode.OK)).GetProperty("members").EnumerateArray().ToList();
            Assert.Equal(["member", "owner"], members.Select(member => member.GetProperty("role").GetString()).Order());
        }
    }

    [Theory]
    [InlineData(Me)]
    [InlineData("party")]
    public async Task Another_site_cannot_delete_anything(string path)
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        anna.DefaultRequestHeaders.Remove("Origin");
        anna.DefaultRequestHeaders.Add("Origin", "http://evil.example");

        await (await anna.DeleteAsync(path == Me ? Me : party)).IsProblem(HttpStatusCode.Forbidden, "bad_origin");

        await (await anna.GetAsync(party)).Json(HttpStatusCode.OK);
    }
}
