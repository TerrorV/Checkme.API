using System.Net;
using System.Net.Http.Json;
using Checkme.Accounts;
using Checkme.Gateway.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>CM-115: "Plans" of docs/accounts-v1.md. That a forged header is removed is in <see cref="InventoryGateTests"/> too.</summary>
public sealed class PlanTests : IAsyncLifetime
{
    private const string Parties = "/accounts/v1/parties";

    private FakeService _inventory = null!;
    private AccountsHost _host = null!;

    public async Task InitializeAsync()
    {
        _inventory = await FakeService.StartAsync();
        _host = NewHost();
    }

    public async Task DisposeAsync()
    {
        _host.Dispose();
        await _inventory.DisposeAsync();
    }

    // ---- The plan by default

    [Theory]
    [InlineData(null, "free")]
    [InlineData(" ", "free")]
    [InlineData("free", "free")]
    [InlineData("paid", "paid")]
    [InlineData("unlimited", "unlimited")]
    public async Task Accounts_from_before_plans_keep_everything_and_get_the_plan_configuration_names(string? configured, string expected)
    {
        using var host = NewHost(("Accounts:DefaultPlan", configured));
        var (anna, boris, home) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var db = new AccountsDbContext(
            new DbContextOptionsBuilder<AccountsDbContext>().UseSqlite($"Data Source={host.DatabasePath}").Options))
        {
            await db.GetService<IMigrator>().MigrateAsync("DeletedParties");
            foreach (var (id, name) in new[] { (anna, "Anna"), (boris, "Boris") })
            {
                await db.Database.ExecuteSqlAsync($"INSERT INTO accounts (id, provider, subject, display_name, created_at) VALUES ({id}, 'test', {name}, {name}, 1)");
            }

            await db.Database.ExecuteSqlAsync($"INSERT INTO parties (id, name, created_at) VALUES ({home}, 'Home', 1)");
            await db.Database.ExecuteSqlAsync($"INSERT INTO members (party_id, account_id, role, joined_at) VALUES ({home}, {anna}, 'Owner', 1), ({home}, {boris}, 'Member', 2)");
        }

        foreach (var name in new[] { "Anna", "Boris" })
        {
            var party = await (await (await host.SignedIn(name)).GetAsync($"{Parties}/{home}")).Json(HttpStatusCode.OK);
            Assert.Equal("Home", party.GetProperty("name").GetString());
            Assert.Equal(expected, party.GetProperty("plan").GetString());
            Assert.Equal([anna, boris], party.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("accountId").GetGuid()));
        }

        // And so do new ones.
        var browser = await host.SignedIn("Anna");
        Assert.Equal(expected, await Plan(browser, await CreateParty(browser)));
        Assert.Equal(expected, await ForwardedPlan(browser, $"{Parties}/{home}"));
    }

    [Theory]
    [InlineData("Free")]
    [InlineData("1")]
    [InlineData("gold")]
    [InlineData("free,paid")]
    public void An_unknown_plan_in_the_configuration_is_refused(string configured)
    {
        using var host = NewHost(("Accounts:DefaultPlan", configured));

        var error = Assert.Throws<InvalidOperationException>(() => host.Services);

        Assert.Contains("Accounts:DefaultPlan", error.Message);
    }

    [Fact]
    public async Task Another_default_reaches_the_parties_for_which_no_plan_was_chosen()
    {
        var anna = await _host.SignedIn("Anna");
        var chosen = await CreateParty(anna);
        var other = await CreateParty(anna);
        Assert.Equal(0, (await Command("set", Id(chosen), "free")).ExitCode);

        await using var gateway = _host.Create(("Accounts:DefaultPlan", "unlimited"));
        var browser = _host.Browser(gateway: gateway);
        using var signIn = await AccountsHost.SignIn(browser, "Anna");

        Assert.Equal("free", await Plan(browser, chosen));
        Assert.Equal("unlimited", await Plan(browser, other));
    }

    // ---- Nobody changes it through the API

    [Fact]
    public async Task An_owner_cannot_change_the_plan_by_any_route()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var id = Guid.NewGuid();
        var party = $"{Parties}/{id}";
        var created = await (await anna.PostAsJsonAsync(Parties, new { id, name = "Home", plan = "unlimited" })).Json(HttpStatusCode.Created);
        Assert.Equal("free", created.GetProperty("plan").GetString());
        await Join(anna, boris, party);
        var annaId = (await (await anna.GetAsync("/accounts/v1/me")).Json(HttpStatusCode.OK)).GetProperty("id").GetGuid();
        var document = Guid.NewGuid();
        // Whatever any of the calls wants, so that it is not refused for something else.
        var body = new Dictionary<string, object>
        {
            ["id"] = id, ["name"] = "Home", ["plan"] = "unlimited", ["Plan"] = "unlimited", ["defaultPlan"] = "unlimited", ["role"] = "owner",
            ["displayName"] = "Anna", ["kind"] = "list", ["access"] = "link", ["feedsInventory"] = false, ["token"] = "x",
        };

        string[] paths =
        [
            Parties, party, $"{party}/plan", $"{party}/plans", $"{party}/members", $"{party}/members/{annaId}", $"{party}/invitations",
            $"{party}/documents", $"{party}/documents/{document}", "/accounts/v1/me", "/accounts/v1/plans", $"/accounts/v1/plans/{id}",
            "/accounts/v1/invitations/look", "/accounts/v1/invitations/accept", "/plans", $"/parties/{id}/plan",
        ];
        foreach (var path in paths)
        {
            foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch })
            {
                foreach (var query in new[] { "", "?plan=unlimited" })
                {
                    using var request = new HttpRequestMessage(method, path + query) { Content = JsonContent.Create(body) };
                    request.Headers.Add("X-Party-Plan", "unlimited");
                    using var response = await anna.SendAsync(request);
                    Assert.True((int)response.StatusCode < 500, $"{method} {path}: {response.StatusCode}");
                }
            }
        }

        Assert.Equal("free", await Plan(anna, party));
        Assert.Equal("free", await Plan(boris, party));
        Assert.Equal("free", await ForwardedPlan(anna, party));
        Assert.Equal([null], await _host.WithDatabase(db => db.Parties.Where(p => p.Id == id).Select(p => p.Plan).ToListAsync()));
    }

    // ---- The operator's command

    [Fact]
    public async Task The_command_changes_one_party_says_so_and_it_counts_from_the_next_call_on()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var home = await CreateParty(anna);
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        var other = await CreateParty(boris);
        await Join(anna, boris, home);
        Assert.Equal("free", await ForwardedPlan(anna, home));

        var (exitCode, output, error) = await Command("set", Id(home), "paid");

        Assert.Equal((0, ""), (exitCode, error));
        Assert.Equal($"Household {Id(home)}, Home: the plan was free (default) and is now paid.", output.Trim());
        Assert.Equal("paid", await Plan(boris, home));
        Assert.Equal("paid", await ForwardedPlan(boris, home));
        Assert.Equal("free", await ForwardedPlan(boris, other));
        Assert.Equal(
            ["2 household(s); plan by default: free", $"{Id(home)}  paid                 Home (owner: Anna)", $"{Id(other)}  free (default)       Home (owner: Boris)"],
            (await Command()).Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("was paid and is now unlimited", (await Command("set", Id(home).ToUpperInvariant(), "unlimited")).Output);
        Assert.Equal("unlimited", await ForwardedPlan(anna, home));
    }

    [Theory]
    [InlineData("gold")]
    [InlineData("Paid")]
    [InlineData("1")]
    [InlineData("")]
    [InlineData("free,paid")]
    public async Task The_command_refuses_an_unknown_plan(string plan)
    {
        var anna = await _host.SignedIn("Anna");
        var home = await CreateParty(anna);

        var (exitCode, output, error) = await Command("set", Id(home), plan);

        Assert.Equal((1, ""), (exitCode, output));
        Assert.Contains("Unknown plan", error);
        Assert.Contains("free (default)", (await Command()).Output);
    }

    [Fact]
    public async Task The_command_refuses_an_unknown_party()
    {
        var anna = await _host.SignedIn("Anna");
        var home = await CreateParty(anna);
        var deleted = await CreateParty(anna);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(deleted)).StatusCode);

        foreach (var party in new[] { Guid.NewGuid().ToString(), Id(deleted), "Home", "" })
        {
            var (exitCode, output, error) = await Command("set", party, "paid");
            Assert.Equal((1, ""), (exitCode, output));
            Assert.Contains("no household", error);
        }

        Assert.Equal("free", await Plan(anna, home));
    }

    [Fact]
    public async Task Any_other_use_of_the_command_changes_nothing()
    {
        var home = await CreateParty(await _host.SignedIn("Anna"));

        foreach (var args in new string[][] { ["set"], ["set", Id(home)], ["set", Id(home), "paid", "x"], [Id(home), "paid"], ["--help"] })
        {
            var (exitCode, output, error) = await Command(args);
            Assert.Equal((2, ""), (exitCode, output));
            Assert.StartsWith("usage:", error);
        }

        Assert.Contains("free (default)", (await Command()).Output);
    }

    [Fact]
    public async Task The_command_leaves_the_database_to_the_gateway()
    {
        using var host = NewHost(); // not started yet

        var (exitCode, _, error) = await Run(host.DatabasePath, []);

        Assert.Equal(1, exitCode);
        Assert.Contains("Start the gateway", error);
        Assert.False(File.Exists(host.DatabasePath));

        var off = new StringWriter();
        Assert.Equal(1, await PlanCommand.RunAsync([], new ConfigurationBuilder().Build(), TextWriter.Null, off));
        Assert.Contains("Accounts are off", off.ToString());
    }

    [Fact]
    public async Task A_name_cannot_steer_the_operators_terminal()
    {
        var anna = await _host.SignedIn("Anna");
        await CreateParty(anna);
        await _host.WithDatabase(async db =>
        {
            // Refused since CM-141, but one from before may still be there.
            (await db.Parties.SingleAsync()).Name = "A\u001b[2J\nB‮C👨‍👩‍👧";
            return await db.SaveChangesAsync();
        });

        var output = (await Command()).Output;

        Assert.Contains("A�[2J�B�C👨‍👩‍👧 (owner: Anna)", output);
        Assert.DoesNotContain('\u001b', output);
    }

    // ---- Helpers

    private AccountsHost NewHost(params (string Key, string? Value)[] settings) => new(
    [
        ("Accounts:InventoryApiKey", "the-key"),
        ("ReverseProxy:Clusters:inventory:Destinations:local:Address", _inventory.Address),
        .. settings,
    ]);

    private static string Id(string party) => party.Split('/')[^1];

    private static async Task<string?> Plan(HttpClient member, string party) =>
        (await (await member.GetAsync(party)).Json(HttpStatusCode.OK)).GetProperty("plan").GetString();

    /// <summary>The plan InventoryService is told, whatever the browser says it is.</summary>
    private async Task<string> ForwardedPlan(HttpClient member, string party)
    {
        var target = $"/api/Items/{Guid.NewGuid()}";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/parties/{Id(party)}/inventory{target}");
        request.Headers.Add("x-party-plan", ["paid", "unlimited", "forged"]);
        Assert.Equal(HttpStatusCode.NoContent, (await member.SendAsync(request)).StatusCode);
        return Assert.Single(_inventory.Calls, call => call.Target == target).Headers["X-Party-Plan"];
    }

    private Task<(int ExitCode, string Output, string Error)> Command(params string[] args) => Run(_host.DatabasePath, args);

    /// <summary>The command as the operator runs it: next to the gateway, with a configuration like its own.</summary>
    private static async Task<(int ExitCode, string Output, string Error)> Run(string databasePath, string[] args)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Accounts:Enabled"] = "true",
            ["Accounts:PublicOrigin"] = "https://app.example",
            ["Accounts:CheckmeApiKey"] = "the-key",
            ["ConnectionStrings:Accounts"] = $"Data Source={databasePath}",
        }).Build();
        var (output, error) = (new StringWriter(), new StringWriter());
        var exitCode = await PlanCommand.RunAsync(args, configuration, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }
}
