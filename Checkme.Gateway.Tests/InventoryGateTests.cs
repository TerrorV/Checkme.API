using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>CM-094: who reaches InventoryService, where and as whom ("Forwarded calls" of docs/accounts-v1.md).</summary>
public sealed class InventoryGateTests : IAsyncLifetime
{
    private const string Key = "the-key-of-the-inventory-service";
    private static readonly string[] Trusted = ["X-Api-Key", "X-Party-Id", "X-Member-Id", "X-Member-Role", "X-Party-Plan"];

    private FakeService _checkme = null!;
    private FakeService _inventory = null!;
    private AccountsHost _host = null!;

    public async Task InitializeAsync()
    {
        _checkme = await FakeService.StartAsync();
        _inventory = await FakeService.StartAsync();
        _host = NewHost();
        _host.UseKestrel();
    }

    public async Task DisposeAsync()
    {
        _host.Dispose();
        await _checkme.DisposeAsync();
        await _inventory.DisposeAsync();
    }

    // ---- Who

    [Fact]
    public async Task Members_get_through_as_themselves_and_nobody_else_does()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var mallory = await _host.SignedIn("Mallory");
        var party = await CreateParty(anna);
        await CreateParty(mallory);
        await Join(anna, boris, party);
        var items = $"{Inventory(party)}/api/Items";

        foreach (var (browser, role) in new[] { (anna, "owner"), (boris, "member") })
        {
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
            {
                using var response = await browser.SendAsync(new HttpRequestMessage(method, items) { Content = new StringContent("{}") });
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                var call = Forwarded()[^1];
                Assert.Equal($"{method} /api/Items {{}}", call.ToString());
                Assert.Equal([Key, party.Split('/')[^1], await Id(browser), role, "free"], Trusted.Select(name => call.Headers[name]));
                Assert.DoesNotContain("Cookie", call.Headers.Keys);
            }
        }

        var before = Forwarded().Count;
        var guest = _host.Browser();
        await (await guest.GetAsync(items)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await guest.PostAsync(items, null)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        using var refused = await mallory.GetAsync(items);
        Assert.Equal("no-store", refused.Headers.CacheControl?.ToString());
        await refused.IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await mallory.PostAsync(items, null)).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await anna.GetAsync($"/parties/{Guid.NewGuid()}/inventory/api/Items")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await anna.GetAsync($"/parties/{Guid.Empty}/inventory/api/Items")).IsProblem(HttpStatusCode.NotFound, "not_found");

        // Removed: from the next call on.
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{party}/members/{await Id(boris)}")).StatusCode);
        await (await boris.GetAsync(items)).IsProblem(HttpStatusCode.NotFound, "not_found");
        Assert.Equal(before, Forwarded().Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://evil.example")]
    public async Task Another_site_cannot_change_the_stock(string? origin)
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        anna.DefaultRequestHeaders.Remove("Origin");
        if (origin is not null)
        {
            anna.DefaultRequestHeaders.Add("Origin", origin);
        }

        foreach (var method in new[] { "POST", "PUT", "PATCH", "DELETE", "OPTIONS" })
        {
            await (await anna.SendAsync(new HttpRequestMessage(new HttpMethod(method), $"{Inventory(party)}/api/Items/1"))).IsProblem(HttpStatusCode.Forbidden, "bad_origin");
        }

        Assert.Empty(Forwarded());
        Assert.Equal(HttpStatusCode.NoContent, (await anna.GetAsync($"{Inventory(party)}/api/Items/1")).StatusCode);
    }

    [Fact]
    public async Task Forged_headers_never_reach_a_service()
    {
        var anna = await _host.SignedIn("Anna");
        var mallory = await _host.SignedIn("Mallory");
        var home = await CreateParty(anna);
        var theirs = await CreateParty(mallory);
        await Join(mallory, anna, theirs); // Anna is no owner there
        var list = Guid.NewGuid();

        foreach (var path in new[] { $"{Inventory(theirs)}/api/Items", $"/api/v2/lists/{list}", "/health", "/openapi/v2.json" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            foreach (var name in Trusted)
            {
                request.Headers.TryAddWithoutValidation(name.ToLowerInvariant(), ["forged", home.Split('/')[^1]]);
            }

            // Named as belonging to one connection only, which a proxy might take as a reason to drop them afterwards.
            request.Headers.TryAddWithoutValidation("Connection", string.Join(", ", Trusted));
            Assert.Equal(HttpStatusCode.NoContent, (await anna.SendAsync(request)).StatusCode);
        }

        var call = Assert.Single(Forwarded());
        Assert.Equal([Key, theirs.Split('/')[^1], await Id(anna), "member", "free"], Trusted.Select(name => call.Headers[name]));
        Assert.Equal(3, _checkme.Calls.Count);
        Assert.All(_checkme.Calls, other => Assert.Empty(other.Headers.Keys.Intersect(Trusted, StringComparer.OrdinalIgnoreCase)));
    }

    // ---- Staff

    [Fact]
    public async Task Staff_are_refused_until_the_operator_says_that_InventoryService_knows_them()
    {
        var (_, stefan, party) = await Business(_host);

        foreach (var method in new[] { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" })
        {
            foreach (var path in new[] { "Items", "Items/5/movements", "recognition/settings", "anything" })
            {
                using var response = await stefan.SendAsync(Forged(new HttpMethod(method), $"{Inventory(party)}/api/{path}"));
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
                if (method != "HEAD")
                {
                    await response.IsProblem(HttpStatusCode.Forbidden, "owner_or_member_only");
                }
            }
        }

        Assert.Empty(Forwarded());
    }

    [Fact]
    public async Task With_the_setting_each_role_arrives_as_what_it_is_whatever_the_browser_says()
    {
        using var host = NewHost(("Accounts:StaffInventory", "true"));
        host.UseKestrel();
        var (anna, stefan, party) = await Business(host);
        var boris = await host.SignedIn("Boris");
        await Join(anna, boris, party);

        foreach (var (browser, role) in new[] { (anna, "owner"), (boris, "member"), (stefan, "staff") })
        {
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
            {
                Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(Forged(method, $"{Inventory(party)}/api/Items"))).StatusCode);
                Assert.Equal([Key, party.Split('/')[^1], await Id(browser), role, "free"], Trusted.Select(name => Forwarded()[^1].Headers[name]));
            }
        }

        // Another role: from the next call on.
        Assert.Equal(HttpStatusCode.OK, (await anna.PatchAsJsonAsync($"{party}/members/{await Id(boris)}", new { role = "staff" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await boris.GetAsync($"{Inventory(party)}/api/Items")).StatusCode);
        Assert.Equal("staff", Forwarded()[^1].Headers["X-Member-Role"]);
    }

    /// <summary>A business with its owner and one of its staff.</summary>
    private static async Task<(HttpClient Owner, HttpClient Staff, string Party)> Business(AccountsHost host)
    {
        var (anna, stefan) = (await host.SignedIn("Anna"), await host.SignedIn("Stefan"));
        var party = await CreateParty(anna, "business");
        await Join(anna, stefan, party, "staff");
        return (anna, stefan, party);
    }

    /// <summary>A call that claims to come from an owner, in every way a proxy could misread.</summary>
    private static HttpRequestMessage Forged(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        foreach (var name in new[] { "X-Member-Role", "x-member-role" })
        {
            request.Headers.TryAddWithoutValidation(name, ["owner", "member"]);
        }

        request.Headers.TryAddWithoutValidation("Connection", "X-Member-Role");
        return request;
    }

    // ---- Where

    [Theory]
    [InlineData("{party}/api/Items/5/movements?a=%2F..&b", "/api/Items/5/movements?a=%2F..&b")]
    [InlineData("{party}/API/items/", "/api/items")]
    [InlineData("{party}/api/recognition/settings/engines/my_engine-1.5/key", "/api/recognition/settings/engines/my_engine-1.5/key")]
    [InlineData("{party}/api/Items/../%49tems/5", "/api/Items/5")]
    [InlineData("{party}/api/internals", "/api/internals")]
    public async Task The_prefix_is_removed(string path, string expected)
    {
        var (party, cookie) = await SignedInParty();

        Assert.StartsWith("HTTP/1.1 204", await Raw("GET", path.Replace("{party}", party), cookie));

        Assert.Equal(expected, Assert.Single(Forwarded()).Target);
    }

    [Theory]
    [InlineData("{party}/api/internal")]
    [InlineData("{party}/api/internal/parties/{id}")]
    [InlineData("{party}/api/internal/parties/{id}/intake-lists")]
    [InlineData("{party}/API/INTERNAL/parties/{id}")]
    [InlineData("{party}/api/%69nternal/parties/{id}")]
    [InlineData("{party}/api/%2569nternal/parties/{id}")]
    [InlineData("{party}/%61pi/%49%4E%54%45%52%4E%41%4C/parties/{id}")]
    [InlineData("{party}//api/internal/parties/{id}")]
    [InlineData("{party}/api//internal/parties/{id}")]
    [InlineData("{party}/api/internal//parties/{id}")]
    [InlineData("{party}/api/internal/parties//{id}")]
    [InlineData("{party}/api/./internal/parties/{id}")]
    [InlineData("{party}/api/%2e/internal/parties/{id}")]
    [InlineData("{party}/api/Items/../internal/parties/{id}")]
    [InlineData("{party}/api/Items/%2e%2e/internal/parties/{id}")]
    [InlineData("{party}/api/Items/.%2E/internal/parties/{id}")]
    [InlineData("{party}/api/Items/%252e%252e/internal/parties/{id}")]
    [InlineData("{party}/api/Items/..%2Finternal/parties/{id}")]
    [InlineData("{party}/api/Items%2F..%2Finternal%2Fparties%2F{id}")]
    [InlineData("{party}/api/Items/..%5Cinternal/parties/{id}")]
    [InlineData("{party}/api/Items\\..\\internal/parties/{id}")]
    [InlineData("{party}/api/Items/..;/internal/parties/{id}")]
    [InlineData("{party}/api/Items/.../internal/parties/{id}")]
    [InlineData("{party}/api%2Finternal%2Fparties%2F{id}")]
    [InlineData("{party}/api%5Cinternal%5Cparties%5C{id}")]
    [InlineData("{party}/api/internal;a=b/parties/{id}")]
    [InlineData("{party}/api/internal%20/parties/{id}")]
    [InlineData("{party}/api/internal%09/parties/{id}")]
    [InlineData("{party}/api/internal%00/parties/{id}")]
    [InlineData("{party}/api/internal%3F/parties/{id}")]
    [InlineData("{party}/api/internal%23/parties/{id}")]
    [InlineData("{party}/api/%C4%B1nternal/parties/{id}")]
    [InlineData("{party}/api/%EF%BD%89nternal/parties/{id}")]
    [InlineData("{party}/api/%C1%A9nternal/parties/{id}")]
    [InlineData("{party}/internal/parties/{id}")]
    [InlineData("{party}/../../../api/internal/parties/{id}")]
    [InlineData("{party}/../inventory/api/internal/parties/{id}")]
    [InlineData("{party}/%2e%2e/%2e%2e/%2e%2e/inventory/api/internal/parties/{id}")]
    [InlineData("http://app.example{party}/api/internal/parties/{id}")]
    [InlineData("http://app.example/api/internal/parties/{id}")]
    [InlineData("/api/internal/parties/{id}")]
    [InlineData("/inventory/api/internal/parties/{id}")]
    [InlineData("/INVENTORY/api/internal/parties/{id}")]
    [InlineData("/inventory//api/internal/parties/{id}")]
    [InlineData("/%69nventory/api/internal/parties/{id}")]
    [InlineData("/health/../inventory/api/internal/parties/{id}")]
    [InlineData("/api/v2/lists/../../internal/parties/{id}")]
    public async Task The_internal_calls_cannot_be_reached_in_any_spelling(string path)
    {
        var (party, cookie) = await SignedInParty();
        path = path.Replace("{party}", party).Replace("{id}", party.Split('/')[2]);

        foreach (var method in new[] { "DELETE", "PUT", "GET" })
        {
            // Not found, or no valid request at all.
            Assert.Matches("^HTTP/1.1 (404|400) ", await Raw(method, path, cookie));
        }

        Assert.Empty(Forwarded());
        Assert.Empty(_checkme.Calls);
    }

    /// <summary>Answered by the app shell or by Checkme.API, which has nothing of the kind.</summary>
    [Theory]
    [InlineData("//api/internal/parties/{id}")]
    [InlineData("//inventory/api/internal/parties/{id}")]
    [InlineData("/%2Finventory/api/internal/parties/{id}")]
    [InlineData("/%2Fparties/{id}/inventory/api/internal/parties/{id}")]
    [InlineData("/openapi/..%2Finventory/api/internal/parties/{id}")]
    [InlineData("/openapi/..%5Cinventory/api/internal/parties/{id}")]
    public async Task Nor_does_a_path_that_belongs_to_others_lead_there(string path)
    {
        var (party, cookie) = await SignedInParty();

        foreach (var method in new[] { "DELETE", "PUT", "GET" })
        {
            Assert.StartsWith("HTTP/1.1 ", await Raw(method, path.Replace("{id}", party.Split('/')[2]), cookie));
        }

        Assert.Empty(Forwarded());
    }

    [Theory]
    [InlineData("{party}")]
    [InlineData("{party}/")]
    [InlineData("{party}/api")]
    [InlineData("{party}/swagger/v1/swagger.json")]
    [InlineData("{party}/health")]
    [InlineData("{party}x/api/Items")]
    [InlineData("/parties")]
    [InlineData("/parties/x/inventory/api/Items")]
    [InlineData("/parties/x")]
    public async Task Anything_else_under_parties_is_404_and_not_the_app(string path)
    {
        var (party, cookie) = await SignedInParty();

        var answer = await Raw("GET", path.Replace("{party}", party), cookie);

        Assert.StartsWith("HTTP/1.1 404", answer);
        Assert.Contains("not_found", answer);
        Assert.Empty(Forwarded());
    }

    [Fact]
    public async Task The_way_without_accounts_is_closed()
    {
        var anna = await _host.SignedIn("Anna");
        var party = await CreateParty(anna);
        anna.DefaultRequestHeaders.Add("X-Api-Key", Key); // someone who knows it from before
        anna.DefaultRequestHeaders.Add("X-Party-Id", party.Split('/')[^1]);

        foreach (var path in new[] { "/inventory/api/Items", "/Inventory/api/Items", "/inventory/", "/inventory" })
        {
            await (await anna.GetAsync(path)).IsProblem(HttpStatusCode.NotFound, "not_found");
            await (await anna.PostAsync(path, null)).IsProblem(HttpStatusCode.NotFound, "not_found");
        }

        Assert.Empty(Forwarded());
    }

    // ---- Configuration

    [Fact]
    public async Task Without_a_key_there_is_no_inventory()
    {
        using var host = NewHost(("Accounts:InventoryApiKey", " "));
        var anna = await host.SignedIn("Anna");
        var party = await CreateParty(anna);

        await (await anna.GetAsync($"{Inventory(party)}/api/Items")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await anna.GetAsync("/inventory/api/Items")).IsProblem(HttpStatusCode.NotFound, "not_found");
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(party)).StatusCode);

        Assert.Empty(_inventory.Calls);
    }

    [Fact]
    public void A_key_that_no_header_can_hold_is_refused_without_showing_it()
    {
        using var host = NewHost(("Accounts:InventoryApiKey", "geheim-ключ"));

        var error = Assert.Throws<InvalidOperationException>(() => host.Services);

        Assert.Contains("Accounts:InventoryApiKey", error.Message);
        Assert.DoesNotContain("geheim", error.Message);
    }

    [Fact]
    public async Task With_accounts_off_the_browser_still_brings_the_key()
    {
        using var host = NewHost(("Accounts:Enabled", "false"));
        var browser = host.Browser();
        browser.DefaultRequestHeaders.Add("X-Api-Key", "from the browser");

        Assert.Equal(HttpStatusCode.NoContent, (await browser.GetAsync("/inventory/api/Items")).StatusCode);
        Assert.Equal("shell", await browser.GetStringAsync("/parties/x/inventory/api/Items"));

        var call = Assert.Single(_inventory.Calls);
        Assert.Equal("/api/Items", call.Target);
        Assert.Equal("from the browser", call.Headers["X-Api-Key"]);
    }

    [Fact]
    public async Task The_key_is_in_no_log_and_no_answer()
    {
        var (party, cookie) = await SignedInParty();

        var answer = await Raw("GET", $"{party}/api/Items", cookie);

        Assert.Single(Forwarded());
        Assert.DoesNotContain(Key, answer);
        Assert.DoesNotContain(_host.Log.Entries, entry => entry.Contains(Key));
    }

    // ---- Helpers

    private AccountsHost NewHost(params (string Key, string? Value)[] settings) => new(
    [
        ("Accounts:InventoryApiKey", Key),
        ("ReverseProxy:Clusters:checkme:Destinations:local:Address", _checkme.Address),
        ("ReverseProxy:Clusters:inventory:Destinations:local:Address", _inventory.Address),
        .. settings,
    ]);

    private static string Inventory(string party) => $"/parties/{party.Split('/')[^1]}/inventory";

    /// <summary>What reached InventoryService. In these tests the gateway has nothing to tell it by itself.</summary>
    private IReadOnlyList<FakeService.Call> Forwarded() => _inventory.Calls;

    private static async Task<string> Id(HttpClient browser) =>
        (await (await browser.GetAsync("/accounts/v1/me")).Json(HttpStatusCode.OK)).GetProperty("id").GetString()!;

    /// <summary>The inventory of a new party and the cookie of its owner.</summary>
    private async Task<(string Party, string Cookie)> SignedInParty()
    {
        var browser = _host.Browser(handleCookies: false);
        using var signIn = await AccountsHost.SignIn(browser, "Anna");
        var cookie = $"gateway-session={signIn.Token()}";
        browser.DefaultRequestHeaders.Add("Cookie", cookie);
        return (Inventory(await CreateParty(browser)), cookie);
    }

    /// <summary>Sends the request target exactly as written, which no HTTP client would do, and returns the whole answer.</summary>
    private async Task<string> Raw(string method, string target, string cookie)
    {
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, _host.Browser().BaseAddress!.Port);
        await using var stream = socket.GetStream();
        await stream.WriteAsync(Encoding.Latin1.GetBytes(
            $"{method} {target} HTTP/1.1\r\nHost: app.example\r\nOrigin: {AccountsHost.Origin}\r\nCookie: {cookie}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(30));
    }
}
