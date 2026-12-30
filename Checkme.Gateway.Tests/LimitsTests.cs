using System.Net;
using System.Net.Http.Json;
using Checkme.Accounts;
using Microsoft.EntityFrameworkCore;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>CM-139: "Limits" of docs/accounts-v1.md. The address of a client behind a proxy is in <see cref="PublicOriginTests"/>.</summary>
public sealed class LimitsTests : IAsyncLifetime
{
    private const string Me = "/accounts/v1/me";
    private const string Parties = "/accounts/v1/parties";

    private FakeService _inventory = null!;

    public async Task InitializeAsync() => _inventory = await FakeService.StartAsync();

    public async Task DisposeAsync() => await _inventory.DisposeAsync();

    // ---- Parties per owner

    [Fact]
    public async Task An_account_owns_so_many_parties_and_no_more()
    {
        using var host = Host(("Accounts:Limits:PartiesPerOwner", "2"));
        var (anna, boris) = (await host.SignedIn("Anna"), await host.SignedIn("Boris"));
        var first = await CreateParty(anna);
        var id = Guid.NewGuid();
        await (await anna.PostAsJsonAsync(Parties, new { id, name = "Second" })).Json(HttpStatusCode.Created);

        await (await anna.PostAsJsonAsync(Parties, new { name = "Third" })).IsProblem(HttpStatusCode.Conflict, "too_many_parties");

        // A repeated request is no third party, belonging to somebody else's is not owning it, and others have their own count.
        await (await anna.PostAsJsonAsync(Parties, new { id, name = "Second" })).Json(HttpStatusCode.OK);
        var theirs = await CreateParty(boris);
        await Join(boris, anna, theirs);
        Assert.Equal(3, await PartyCount(anna));

        // Nor does she become an owner of it; there is room again when she has deleted one.
        var owner = new { role = "owner" };
        await (await boris.PatchAsJsonAsync($"{theirs}/members/{await AccountId(anna)}", owner)).IsProblem(HttpStatusCode.Conflict, "too_many_parties");
        await (await anna.PatchAsJsonAsync($"{first}/members/{await AccountId(anna)}", owner)).Json(HttpStatusCode.OK); // is one already
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(first)).StatusCode);
        await (await boris.PatchAsJsonAsync($"{theirs}/members/{await AccountId(anna)}", owner)).Json(HttpStatusCode.OK);
        await (await anna.PostAsJsonAsync(Parties, new { name = "Third" })).IsProblem(HttpStatusCode.Conflict, "too_many_parties");
    }

    [Fact]
    public async Task Requests_at_once_do_not_get_past_the_limit()
    {
        using var host = Host(("Accounts:Limits:PartiesPerOwner", "3"), ("Accounts:Limits:NewPartiesPerDay", "unlimited"));
        var anna = await host.SignedIn("Anna");

        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => anna.PostAsJsonAsync(Parties, new { name = "Home" })));

        Assert.Equal(3, answers.Count(a => a.StatusCode == HttpStatusCode.Created));
        Assert.Equal(9, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(3, await PartyCount(anna));
    }

    // ---- New parties per day

    [Fact]
    public async Task A_person_makes_so_many_parties_in_a_day_whatever_becomes_of_them()
    {
        using var host = Host(("Accounts:Limits:NewPartiesPerDay", "2"));
        var anna = await host.SignedIn("Anna");
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(await CreateParty(anna))).StatusCode);
        host.Clock.Advance(TimeSpan.FromHours(10));
        await CreateParty(anna);

        using var refused = await anna.PostAsJsonAsync(Parties, new { name = "Third" });
        await refused.IsProblem(HttpStatusCode.TooManyRequests, "too_many_new_parties");
        Assert.Equal(TimeSpan.FromHours(14), refused.Headers.RetryAfter?.Delta);

        // Not with a new account of the same person either; somebody else is not concerned.
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Me)).StatusCode);
        anna = await host.SignedIn("Anna");
        Assert.Equal(0, await PartyCount(anna));
        await (await anna.PostAsJsonAsync(Parties, new { name = "Third" })).IsProblem(HttpStatusCode.TooManyRequests, "too_many_new_parties");
        await CreateParty(await host.SignedIn("Boris"));

        // A day after the first one there is room for one.
        host.Clock.Advance(TimeSpan.FromHours(14));
        await CreateParty(anna);
        await (await anna.PostAsJsonAsync(Parties, new { name = "Fourth" })).IsProblem(HttpStatusCode.TooManyRequests, "too_many_new_parties");
    }

    // ---- Documents per party

    [Fact]
    public async Task A_party_has_so_many_documents_ended_ones_included()
    {
        using var host = Host(("Accounts:Limits:DocumentsPerParty", "2"));
        var anna = await host.SignedIn("Anna");
        var (party, other) = (await CreateParty(anna), await CreateParty(anna));
        var (list, store) = (Guid.NewGuid(), Guid.NewGuid());
        var wanted = new { kind = "list", name = "Weekly", access = "members", feedsInventory = false };
        await (await Put(anna, party, list, wanted)).Json(HttpStatusCode.Created);
        await (await Put(anna, party, store, new { kind = "store", name = "Mill", access = "link" })).Json(HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{party}/documents/{store}")).StatusCode);

        await (await Put(anna, party, Guid.NewGuid(), wanted)).IsProblem(HttpStatusCode.Conflict, "too_many_documents");

        // Those it has can be changed, and another party has its own count.
        await (await Put(anna, party, list, new { kind = "list", name = "Daily", access = "members", feedsInventory = false })).Json(HttpStatusCode.OK);
        await (await Put(anna, other, Guid.NewGuid(), wanted)).Json(HttpStatusCode.Created);
        Assert.Equal(2, (await (await anna.GetAsync($"{party}/documents")).Json(HttpStatusCode.OK)).GetArrayLength());
    }

    // ---- Sign-ins and new accounts per address and hour

    [Fact]
    public async Task An_address_has_so_many_sign_ins_in_an_hour()
    {
        using var host = Host(("Accounts:Limits:SignInsPerHour", "3"));
        var busy = From(host, "198.51.100.7");
        foreach (var name in new[] { "Anna", "Anna", "Boris" })
        {
            Assert.Equal(HttpStatusCode.SeeOther, (await AccountsHost.SignIn(busy, name)).StatusCode);
            host.Clock.Advance(TimeSpan.FromMinutes(10));
        }

        using var refused = await AccountsHost.SignIn(busy, "Anna");
        await refused.IsProblem(HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.Equal(TimeSpan.FromMinutes(30), refused.Headers.RetryAfter?.Delta);
        Assert.Null(refused.SetCookie());
        Assert.DoesNotContain(host.Log.Entries, entry => entry.StartsWith("Warning") && entry.Contains("198.51.100.7"));

        // The session this browser has goes on, others sign in, and after the hour so does this address.
        Assert.Equal(HttpStatusCode.OK, (await busy.GetAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await AccountsHost.SignIn(From(host, "198.51.100.8"), "Anna")).StatusCode);
        host.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(HttpStatusCode.SeeOther, (await AccountsHost.SignIn(busy, "Anna")).StatusCode);
    }

    [Theory]
    [InlineData("198.51.100.7", "::ffff:198.51.100.7", "198.51.100.8")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff::9", "2001:db8:1:3::1")]
    public async Task An_address_makes_so_many_accounts_in_an_hour(string address, string same, string other)
    {
        using var host = Host(("Accounts:Limits:NewAccountsPerHour", "2"));
        Assert.Equal(HttpStatusCode.SeeOther, (await AccountsHost.SignIn(From(host, address), "Anna")).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await AccountsHost.SignIn(From(host, same), "Boris")).StatusCode);

        using var refused = await AccountsHost.SignIn(From(host, address), "Clara");
        await refused.IsProblem(HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.Equal(TimeSpan.FromHours(1), refused.Headers.RetryAfter?.Delta);
        Assert.Equal(2, await host.WithDatabase(db => db.Accounts.CountAsync()));

        // Whoever has an account comes in.
        Assert.Equal(HttpStatusCode.SeeOther, (await AccountsHost.SignIn(From(host, same), "Anna")).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await AccountsHost.SignIn(From(host, other), "Clara")).StatusCode);
    }

    // ---- Free photos per owner

    [Fact]
    public async Task Only_the_first_free_party_of_an_owner_has_free_photos()
    {
        using var host = Host();
        var (anna, boris) = (await host.SignedIn("Anna"), await host.SignedIn("Boris"));
        var parties = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            parties.Add(await CreateParty(anna));
            host.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Equal(["none", "none", "free"], [await PlanSent(anna, parties[2]), await PlanSent(anna, parties[1]), await PlanSent(anna, parties[0])]);

        // For whoever asks, and the app still says which plan it is.
        await Join(anna, boris, parties[1]);
        Assert.Equal("none", await PlanSent(boris, parties[1]));
        Assert.Equal("free", (await (await boris.GetAsync(parties[1])).Json(HttpStatusCode.OK)).GetProperty("plan").GetString());

        // A party of his own is his first, though he is in another one as a member.
        Assert.Equal("free", await PlanSent(boris, await CreateParty(boris)));
    }

    [Fact]
    public async Task Another_plan_is_not_concerned_and_takes_no_free_photos()
    {
        using var host = Host();
        var anna = await host.SignedIn("Anna");
        var paid = await CreateParty(anna);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var free = await CreateParty(anna);
        var id = Guid.Parse(paid.Split('/')[^1]);
        await host.WithDatabase(db => db.Parties.Where(p => p.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Plan, PartyPlan.Paid)));

        Assert.Equal(["paid", "free"], [await PlanSent(anna, paid), await PlanSent(anna, free)]);
    }

    [Fact]
    public async Task The_free_photos_of_a_month_stay_where_they_were_used()
    {
        using var host = Host();
        var anna = await host.SignedIn("Anna");
        var first = await CreateParty(anna);
        host.Clock.Advance(TimeSpan.FromMinutes(1));

        // Reading settles nothing: a party made by mistake can be deleted for another one.
        Assert.Equal("free", await PlanSent(anna, first, HttpMethod.Get));
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(first)).StatusCode);
        var second = await CreateParty(anna);
        Assert.Equal("free", await PlanSent(anna, second));

        // From then on neither a new party nor a new account of the same person gets them again.
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(second)).StatusCode);
        Assert.Equal("none", await PlanSent(anna, await CreateParty(anna)));
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Me)).StatusCode);
        anna = await host.SignedIn("Anna");
        var third = await CreateParty(anna);
        Assert.Equal("none", await PlanSent(anna, third));

        // The clock of the tests begins on 26 December.
        host.Clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal("free", await PlanSent(anna, third));
    }

    [Fact]
    public async Task Handing_a_party_on_brings_no_more_than_the_new_owner_has()
    {
        using var host = Host();
        var (anna, boris) = (await host.SignedIn("Anna"), await host.SignedIn("Boris"));
        var home = await CreateParty(boris);
        Assert.Equal("free", await PlanSent(boris, home));
        var first = await CreateParty(anna);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await CreateParty(anna);
        Assert.Equal("free", await PlanSent(anna, first));

        // Boris has his already, so as an owner of Anna's second party he brings none; as one of her first he takes none away.
        foreach (var (party, expected) in new[] { (first, "free"), (second, "none") })
        {
            await Join(anna, boris, party);
            await (await anna.PatchAsJsonAsync($"{party}/members/{await AccountId(boris)}", new { role = "owner" })).Json(HttpStatusCode.OK);
            Assert.Equal(expected, await PlanSent(boris, party));
        }

        Assert.Equal("free", await PlanSent(boris, home));
        // When Anna leaves the first one, nobody's free photos are there.
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{first}/members/{await AccountId(anna)}")).StatusCode);
        Assert.Equal("none", await PlanSent(boris, first));
    }

    [Fact]
    public async Task Calls_at_once_settle_it_once()
    {
        using var host = Host();
        var anna = await host.SignedIn("Anna");
        var first = await CreateParty(anna);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await CreateParty(anna);

        var plans = await Task.WhenAll(Enumerable.Range(0, 16).Select(i => PlanSent(anna, i % 2 == 0 ? first : second)));

        Assert.Equal(Enumerable.Range(0, 16).Select(i => i % 2 == 0 ? "free" : "none"), plans);
        Assert.Equal(1, await host.WithDatabase(db => db.FreePhotos.CountAsync()));
    }

    [Fact]
    public async Task What_is_remembered_of_a_person_says_nothing_and_goes_with_the_next_sign_in_after_it_counts()
    {
        using var host = Host(("Accounts:Limits:NewPartiesPerDay", "5"));
        var anna = await host.SignedIn("Anna");
        await PlanSent(anna, await CreateParty(anna));
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Me)).StatusCode);

        var persons = await host.WithDatabase(async db => (await db.FreePhotos.Select(f => f.Person).ToListAsync())
            .Concat(await db.NewParties.Select(p => p.Person).ToListAsync()).ToList());
        Assert.Equal(2, persons.Count);
        Assert.All(persons, person => Assert.Matches("^[0-9A-F]{64}$", person));

        host.Clock.Advance(TimeSpan.FromDays(6));
        await host.SignedIn("Boris");
        Assert.Equal(0, await host.WithDatabase(async db => await db.FreePhotos.CountAsync() + await db.NewParties.CountAsync()));
    }

    // ---- The configuration

    public static TheoryData<string, string?, bool> Installations => new()
    {
        { "https://app.example", null, true },
        { "https://app.example", "paid", true },
        { "https://app.example", "unlimited", false },
        { "https://app.test", null, false },
        { "https://192.168.1.7", null, false },
    };

    /// <summary>Without a word in the configuration there are limits only where strangers come in and not everything is unlimited.</summary>
    [Theory]
    [MemberData(nameof(Installations))]
    public void The_usual_limits_are_for_a_public_address_where_not_every_party_is_unlimited(string origin, string? plan, bool limited)
    {
        using var host = new AccountsHost(
            ("Accounts:CheckmeApiKey", "the-key"), ("Accounts:PublicOrigin", origin), ("Accounts:DefaultPlan", plan), ("Accounts:AllowInsecureHttp", null), ("Accounts:TestSignIn", null));

        Assert.Equal(limited ? new AccountLimits(10, 5, 1000, 524_288_000) : new AccountLimits(), Settings(host).Limits);
        Assert.Equal(limited ? (100, 20) : (null, (int?)null), (Settings(host).SignInsPerHour, Settings(host).NewAccountsPerHour));
    }

    [Fact]
    public void What_is_configured_counts_everywhere()
    {
        using var on = new AccountsHost(("Accounts:DefaultPlan", "unlimited"), ("Accounts:Limits:PartiesPerOwner", "3"));
        Assert.Equal(new AccountLimits(PartiesPerOwner: 3), Settings(on).Limits);

        using var off = new AccountsHost(
            ("Accounts:CheckmeApiKey", "the-key"), ("Accounts:PublicOrigin", "https://app.example"), ("Accounts:AllowInsecureHttp", null), ("Accounts:TestSignIn", null),
            ("Accounts:Limits:PartiesPerOwner", "unlimited"));
        Assert.Equal(new AccountLimits(null, 5, 1000, 524_288_000), Settings(off).Limits);
    }

    [Theory]
    [InlineData("PartiesPerOwner", "0")]
    [InlineData("NewPartiesPerDay", "-1")]
    [InlineData("DocumentsPerParty", "many")]
    [InlineData("DocumentsPerParty", "2147483648")]
    [InlineData("PictureBytesPerParty", "50 MB")]
    [InlineData("SignInsPerHour", "1.5")]
    [InlineData("NewAccountsPerHour", "Unlimited ones")]
    public void A_limit_that_is_no_number_stops_the_start(string name, string value)
    {
        using var host = new AccountsHost(($"Accounts:Limits:{name}", value));

        var error = Assert.Throws<InvalidOperationException>(() => host.Services);

        Assert.Contains($"Accounts:Limits:{name}", error.Message);
    }

    [Fact]
    public void A_limit_on_pictures_needs_the_key_for_Checkme_API()
    {
        using var host = new AccountsHost(("Accounts:Limits:PictureBytesPerParty", "1000"));

        Assert.Contains("Accounts:CheckmeApiKey", Assert.Throws<InvalidOperationException>(() => host.Services).Message);
    }

    // ---- Helpers

    private AccountsHost Host(params (string Key, string? Value)[] settings) => new(
    [
        ("Accounts:InventoryApiKey", "the-key"),
        ("ReverseProxy:Clusters:inventory:Destinations:local:Address", _inventory.Address),
        .. settings,
    ]);

    private static Checkme.Gateway.Accounts.AccountsSettings Settings(AccountsHost host) =>
        (Checkme.Gateway.Accounts.AccountsSettings)host.Services.GetService(typeof(Checkme.Gateway.Accounts.AccountsSettings))!;

    private static HttpClient From(AccountsHost host, string address)
    {
        var browser = host.Browser();
        browser.DefaultRequestHeaders.Add(AccountsHost.AddressHeader, address);
        return browser;
    }

    private static async Task<int> PartyCount(HttpClient browser) =>
        (await (await browser.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("parties").GetArrayLength();

    private static async Task<Guid> AccountId(HttpClient browser) =>
        (await (await browser.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("id").GetGuid();

    /// <summary>The plan InventoryService is told, by default with a call that could be a photo.</summary>
    private async Task<string> PlanSent(HttpClient member, string party, HttpMethod? method = null)
    {
        var target = $"/api/recognition/{Guid.NewGuid()}";
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, $"/parties/{party.Split('/')[^1]}/inventory{target}");
        Assert.Equal(HttpStatusCode.NoContent, (await member.SendAsync(request)).StatusCode);
        return Assert.Single(_inventory.Calls, call => call.Target == target).Headers["X-Party-Plan"];
    }
}
