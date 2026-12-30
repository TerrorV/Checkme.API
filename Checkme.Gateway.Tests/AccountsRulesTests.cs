using System.Net;
using System.Net.Http.Json;
using System.Text;
using Checkme.Accounts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Checkme.Gateway.Tests;

/// <summary>CM-091: rules 1 to 6 of docs/accounts-v1.md, and the switch that turns accounts on.</summary>
public sealed class AccountsRulesTests
{
    private const string Me = "/accounts/v1/me";
    private const string SignOut = "/accounts/v1/signout";

    // ---- Accounts:Enabled=false

    [Fact]
    public async Task Without_accounts_none_of_it_exists_and_the_other_settings_are_not_looked_at()
    {
        using var host = new AccountsHost(("Accounts:Enabled", null), ("Accounts:PublicOrigin", "nonsense"));
        var browser = host.Browser();

        // Like any path the gateway does not know: the app shell, and 404 for other methods.
        Assert.Equal("shell", await browser.GetStringAsync("/accounts/v1/providers"));
        using var post = await browser.PostAsJsonAsync("/accounts/v1/parties", new { name = "Home" });
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.Null(host.Services.GetService<AccountsDbContext>());
        Assert.False(File.Exists(host.DatabasePath));
    }

    // ---- Rule 1: sessions

    [Fact]
    public async Task Rule1_cookie_is_host_bound_secure_and_hidden_from_scripts()
    {
        using var host = SecureHost();
        var token = await BeginSession(host);

        // A session that has been in use for a while is extended, and its cookie with it.
        host.Clock.Advance(TimeSpan.FromHours(2));
        using var response = await GetMe(host.Browser(), $"__Host-gateway-session={token}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var parts = response.SetCookie()!.Split("; ");
        Assert.Equal(
            ["__Host-gateway-session=" + token, "httponly", "max-age=2592000", "path=/", "samesite=lax", "secure"],
            parts.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Rule1_a_cookie_under_the_unprotected_name_is_ignored_when_https_is_required()
    {
        using var host = SecureHost();
        var token = await BeginSession(host);

        using var response = await GetMe(host.Browser(), $"gateway-session={token}");

        await response.IsProblem(HttpStatusCode.Unauthorized, "signed_out");
    }

    [Fact]
    public async Task Rule1_a_session_in_use_lives_on_and_an_unused_one_ends_after_30_days()
    {
        using var host = new AccountsHost();
        var browser = await host.SignedIn("Anna");
        for (var i = 0; i < 4; i++)
        {
            host.Clock.Advance(TimeSpan.FromDays(29));
            using var alive = await browser.GetAsync(Me);
            Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
            Assert.NotNull(alive.SetCookie());
        }

        // Just extended: no write and no new cookie on the next request.
        using var again = await browser.GetAsync(Me);
        Assert.Null(again.SetCookie());

        host.Clock.Advance(TimeSpan.FromDays(30));
        using var expired = await browser.GetAsync(Me);
        await expired.IsProblem(HttpStatusCode.Unauthorized, "signed_out");
    }

    [Fact]
    public async Task Rule1_signing_out_everywhere_ends_the_session_of_another_browser_at_once()
    {
        using var host = new AccountsHost();
        var phone = await host.SignedIn("Anna");
        var laptop = await host.SignedIn("Anna");
        var other = await host.SignedIn("Boris");
        Assert.Equal(HttpStatusCode.OK, (await laptop.GetAsync(Me)).StatusCode);

        using var signedOut = await phone.PostAsJsonAsync(SignOut, new { everywhere = true });

        Assert.Equal(HttpStatusCode.NoContent, signedOut.StatusCode);
        await (await laptop.GetAsync(Me)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await phone.GetAsync(Me)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync(Me)).StatusCode);
    }

    [Fact]
    public async Task Rule1_signing_out_ends_this_session_only_and_its_cookie_is_worthless()
    {
        using var host = new AccountsHost();
        var laptop = await host.SignedIn("Anna");
        var phone = host.Browser();
        using var signIn = await AccountsHost.SignIn(phone, "Anna");
        var token = signIn.Token();

        using var signedOut = await phone.PostAsync(SignOut, null);

        Assert.Equal(HttpStatusCode.NoContent, signedOut.StatusCode);
        Assert.StartsWith("gateway-session=; expires=Thu, 01 Jan 1970", signedOut.SetCookie());
        using var replayed = await GetMe(host.Browser(), $"gateway-session={token}");
        await replayed.IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        Assert.Equal(HttpStatusCode.OK, (await laptop.GetAsync(Me)).StatusCode);

        // Nobody signed in: still 204.
        Assert.Equal(HttpStatusCode.NoContent, (await phone.PostAsync(SignOut, null)).StatusCode);
    }

    [Fact]
    public async Task Rule1_signing_in_again_replaces_the_session_of_this_browser()
    {
        using var host = new AccountsHost();
        var browser = host.Browser();
        using var first = await AccountsHost.SignIn(browser, "Anna");
        using var second = await AccountsHost.SignIn(browser, "Boris");

        using var old = await GetMe(host.Browser(), $"gateway-session={first.Token()}");
        await old.IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        Assert.Equal("Boris", (await (await browser.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("displayName").GetString());
    }

    // ---- Rule 2: Origin

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("http://evil.example")]
    [InlineData("https://app.test")]
    [InlineData("http://app.test:8080")]
    [InlineData("http://app.test.evil.example")]
    public async Task Rule2_a_changing_call_from_elsewhere_is_refused_and_changes_nothing(string? origin)
    {
        using var host = new AccountsHost();
        using var signIn = await AccountsHost.SignIn(host.Browser(), "Anna");
        var cookie = $"gateway-session={signIn.Token()}";
        var foreign = host.Browser(origin);
        foreign.DefaultRequestHeaders.Add("Cookie", cookie);

        (HttpMethod, string, HttpContent)[] calls =
        [
            (HttpMethod.Patch, Me, JsonContent.Create(new { displayName = "Changed" })),
            (HttpMethod.Post, "/accounts/v1/parties", JsonContent.Create(new { name = "Changed" })),
            (HttpMethod.Patch, $"/accounts/v1/parties/{Guid.NewGuid()}", JsonContent.Create(new { name = "Changed" })),
            (HttpMethod.Post, SignOut, JsonContent.Create(new { everywhere = true })),
            (HttpMethod.Post, "/accounts/v1/signin/test", new FormUrlEncodedContent([new("name", "Mallory")])),
        ];
        foreach (var (method, path, content) in calls)
        {
            using var response = await foreign.SendAsync(new HttpRequestMessage(method, path) { Content = content });
            await response.IsProblem(HttpStatusCode.Forbidden, "bad_origin");
            Assert.Null(response.SetCookie());
        }

        // Reading needs no Origin (browsers send none), the session is alive and nothing has changed.
        var me = await (await GetMe(host.Browser(origin: null), cookie)).Json(HttpStatusCode.OK);
        Assert.Equal("Anna", me.GetProperty("displayName").GetString());
        Assert.Empty(me.GetProperty("parties").EnumerateArray());
        Assert.Equal(1, await host.WithDatabase(db => db.Accounts.CountAsync()));
    }

    // ---- Rules 3 and 4: the configuration

    [Theory]
    [InlineData("Accounts:PublicOrigin", null, "Accounts:PublicOrigin")]
    [InlineData("Accounts:PublicOrigin", "app.example", "Accounts:PublicOrigin")]
    [InlineData("Accounts:PublicOrigin", "ftp://app.example", "Accounts:PublicOrigin")]
    [InlineData("Accounts:PublicOrigin", "https://app.example/app", "Accounts:PublicOrigin")]
    [InlineData("Accounts:PublicOrigin", "https://app.example/?a=b", "Accounts:PublicOrigin")]
    [InlineData("Accounts:PublicOrigin", "https://user@app.example", "Accounts:PublicOrigin")]
    [InlineData("Accounts:PublicOrigin", "http://app.example", "must be https")]
    [InlineData("Accounts:TestSignIn", "true", "Accounts:AllowInsecureHttp=true")]
    [InlineData("Accounts:Providers:google:ClientId", "abc", "Accounts:Providers:google:Authority")]
    [InlineData("Accounts:RateLimit:PermitLimit", "0", "Accounts:RateLimit")]
    [InlineData("Accounts:RateLimit:Window", "00:00:00", "Accounts:RateLimit")]
    [InlineData("ConnectionStrings:Accounts", null, "ConnectionStrings:Accounts")]
    public void Rules3_and_4_a_refused_configuration_stops_the_start(string key, string? value, string message)
    {
        using var host = SecureHost((key, value));

        var error = Assert.Throws<InvalidOperationException>(() => host.Browser());

        Assert.Contains(message, error.Message);
        Assert.False(File.Exists(host.DatabasePath));
    }

    [Fact]
    public void Rule4_test_sign_in_together_with_a_real_provider_stops_the_start()
    {
        using var host = new AccountsHost(("Accounts:Providers:google:ClientId", "abc"));

        var error = Assert.Throws<InvalidOperationException>(() => host.Browser());

        Assert.Contains("cannot be on together with a real provider", error.Message);
    }

    [Theory]
    [InlineData("https://app.example")]
    [InlineData("https://APP.example:443/")]
    public async Task Rule3_the_origin_is_compared_as_browsers_write_it(string configured)
    {
        using var host = SecureHost(("Accounts:PublicOrigin", configured));

        using var response = await host.Browser("https://app.example").PostAsync(SignOut, null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Rule3_insecure_http_is_warned_about_at_every_start_and_drops_secure_and_prefix()
    {
        using var host = new AccountsHost();
        using var response = await AccountsHost.SignIn(host.Browser(), "Anna");

        Assert.StartsWith("gateway-session=", response.SetCookie());
        Assert.DoesNotContain("secure", response.SetCookie(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", response.SetCookie());
        Assert.Contains("samesite=lax", response.SetCookie());

        using var second = host.Create();
        second.CreateClient().Dispose();
        Assert.Equal(2, host.Log.Entries.Count(e => e.StartsWith("Warning Checkme.Gateway.Accounts: Accounts:AllowInsecureHttp is on")));
    }

    [Fact]
    public async Task Rule4_test_sign_in_is_offered_only_when_it_is_on()
    {
        using var on = new AccountsHost();
        var provider = Assert.Single((await (await on.Browser().GetAsync("/accounts/v1/providers")).Json(HttpStatusCode.OK)).EnumerateArray());
        Assert.Equal("test", provider.GetProperty("name").GetString());
        Assert.Equal("Test sign-in", provider.GetProperty("displayName").GetString());

        using var off = SecureHost();
        var browser = off.Browser("https://app.example");
        Assert.Empty((await (await browser.GetAsync("/accounts/v1/providers")).Json(HttpStatusCode.OK)).EnumerateArray());
        await (await browser.GetAsync("/accounts/v1/signin/test")).IsProblem(HttpStatusCode.NotFound, "not_found");
        using var post = await AccountsHost.SignIn(browser, "Anna");
        await post.IsProblem(HttpStatusCode.NotFound, "not_found");
        Assert.Null(post.SetCookie());
    }

    // ---- Rule 5: rate limit

    [Fact]
    public async Task Rule5_sign_in_calls_are_limited_per_address()
    {
        using var host = new AccountsHost(("Accounts:RateLimit:PermitLimit", "3"));
        var busy = host.Browser();
        busy.DefaultRequestHeaders.Add(AccountsHost.AddressHeader, "198.51.100.7");
        Assert.Equal(HttpStatusCode.OK, (await busy.GetAsync("/accounts/v1/signin/test")).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await AccountsHost.SignIn(busy, "Anna")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await busy.GetAsync("/accounts/v1/signin/unknown")).StatusCode);

        using var refused = await AccountsHost.SignIn(busy, "Anna");
        await refused.IsProblem(HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await busy.GetAsync("/accounts/v1/signin/test")).StatusCode);

        // The rest of the app goes on, and so do other addresses.
        Assert.Equal(HttpStatusCode.OK, (await busy.GetAsync(Me)).StatusCode);
        var other = host.Browser();
        other.DefaultRequestHeaders.Add(AccountsHost.AddressHeader, "198.51.100.8");
        Assert.Equal(HttpStatusCode.SeeOther, (await AccountsHost.SignIn(other, "Boris")).StatusCode);
    }

    // ---- Rule 6: the database and the logs

    [Fact]
    public async Task Rule6_the_database_is_made_at_start_keeps_its_data_and_holds_no_token()
    {
        using var host = new AccountsHost();
        var browser = host.Browser();
        using var signIn = await AccountsHost.SignIn(browser, "Anna");
        var token = signIn.Token();

        Assert.False(await host.WithDatabase(db => Task.FromResult(db.Database.HasPendingModelChanges())));
        var account = await host.WithDatabase(db => db.Accounts.SingleAsync());
        Assert.Equal(("test", "Anna", "Anna"), (account.Provider, account.Subject, account.DisplayName));

        // Another start on the same file: the session goes on.
        using var second = host.Create();
        using var client = second.CreateClient();
        using var response = await GetMe(client, $"gateway-session={token}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await host.WithDatabase(db => db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE)"));
        SqliteConnection.ClearAllPools();
        var bytes = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(host.DatabasePath));
        Assert.Contains("Anna", bytes);
        Assert.DoesNotContain(token, bytes);
    }

    [Fact]
    public async Task Rule6_a_log_at_trace_holds_no_name_token_or_cookie()
    {
        await using var upstream = await StartCookieEcho();
        using var host = new AccountsHost(("ReverseProxy:Clusters:checkme:Destinations:local:Address", Address(upstream)));
        host.UseKestrel(); // the real server, so that its own log is looked at too
        var browser = host.Browser();
        using var signIn = await AccountsHost.SignIn(browser, "Zlatomira");
        var token = signIn.Token();

        var created = await (await browser.PostAsJsonAsync("/accounts/v1/parties", new { name = "Vitoshka household" })).Json(HttpStatusCode.Created);
        var party = $"/accounts/v1/parties/{created.GetProperty("id").GetString()}";
        Assert.Equal(HttpStatusCode.OK, (await browser.PatchAsJsonAsync(party, new { name = "Rodopi household" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.PatchAsJsonAsync(Me, new { displayName = "Desislava" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(party)).StatusCode);
        // Invitations: made, looked at, accepted, refused, and the member removed again.
        var invited = await (await browser.PostAsync($"{party}/invitations", null)).Json(HttpStatusCode.Created);
        var invitation = invited.GetProperty("token").GetString()!;
        var guest = await host.SignedIn("Kaloyan");
        foreach (var call in new[] { "look", "accept" })
        {
            Assert.Equal(HttpStatusCode.OK, (await guest.PostAsJsonAsync($"/accounts/v1/invitations/{call}", new { token = invitation })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync($"/accounts/v1/invitations/{call}", new { token = "Guessed-token" })).StatusCode);
        }

        var guestId = (await (await guest.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.OK, (await browser.PatchAsJsonAsync($"{party}/members/{guestId}", new { role = "owner" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.DeleteAsync($"{party}/members/{guestId}")).StatusCode);
        // Documents: registered, changed, listed, refused and ended.
        var document = $"{party}/documents/{Guid.NewGuid()}";
        Assert.Equal(HttpStatusCode.Created, (await browser.PutAsJsonAsync(document, new { kind = "list", name = "Perelik", access = "members", feedsInventory = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.PutAsJsonAsync(document, new { kind = "list", name = "Snezhanka", access = "link", feedsInventory = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PutAsJsonAsync(document, new { kind = "store", name = "Snezhanka", access = "link" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync($"{party}/documents")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.DeleteAsync(document)).StatusCode);
        // Calls that fail, and a forwarded one.
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PatchAsJsonAsync(Me, new { displayName = new[] { "Desislava" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PatchAsync(Me, new StringContent("{\"displayName\":\"Desislava", Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AccountsHost.SignIn(browser, "Zlatomira" + new string('x', 60))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync($"/api/v2/lists/{Guid.NewGuid()}")).StatusCode);
        // Two first sign-ins at once: one of them runs into the unique index.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AccountsHost.SignIn(host.Browser(), "Radostina")));
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsJsonAsync(SignOut, new { everywhere = true })).StatusCode);

        var log = string.Join('\n', host.Log.Entries);
        foreach (var secret in new[] { "Zlatomira", "Desislava", "Radostina", "Vitoshka", "Rodopi", "Kaloyan", "Perelik", "Snezhanka", "Guessed-token", invitation, token, "gateway-session" })
        {
            Assert.DoesNotContain(secret, log, StringComparison.OrdinalIgnoreCase);
        }

        // The capture did see the framework's, the database's and our own entries.
        Assert.Contains("Debug Microsoft.AspNetCore.Server.Kestrel", log);
        Assert.Contains("Request starting HTTP/1.1 POST", log);
        Assert.Contains("Debug Microsoft.EntityFrameworkCore.Database.Command", log);
        Assert.Contains("INSERT INTO \"accounts\"", log);
        Assert.Contains("INSERT INTO \"invitations\"", log);
        Assert.Contains("Information Checkme.Gateway.Accounts: Account ", log);
    }

    [Fact]
    public async Task The_session_cookie_is_not_forwarded_and_other_cookies_are()
    {
        await using var upstream = await StartCookieEcho();
        using var host = new AccountsHost(("ReverseProxy:Clusters:checkme:Destinations:local:Address", Address(upstream)));
        var browser = host.Browser();

        Assert.Equal("a=1; b=2", await Forwarded("a=1; gateway-session=secret; __Host-gateway-session=secret; b=2"));
        Assert.Equal("", await Forwarded("gateway-session=secret"));

        async Task<string> Forwarded(string cookie)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v2/lists/{Guid.NewGuid()}");
            request.Headers.Add("Cookie", cookie);
            using var response = await browser.SendAsync(request);
            return await response.Content.ReadAsStringAsync();
        }
    }

    /// <summary>A gateway as in production: https and no test sign-in, so sessions are begun in the database.</summary>
    private static AccountsHost SecureHost(params (string Key, string? Value)[] settings) => new(
    [
        ("Accounts:PublicOrigin", "https://app.example"),
        ("Accounts:AllowInsecureHttp", null),
        ("Accounts:TestSignIn", null),
        ("Accounts:CheckmeApiKey", "the-key"),
        .. settings,
    ]);

    private static async Task<string> BeginSession(AccountsHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var session = await scope.ServiceProvider.GetRequiredService<SessionStore>()
            .BeginAsync("google", "subject-1", "Anna", CancellationToken.None);
        return session.Token;
    }

    private static Task<HttpResponseMessage> GetMe(HttpClient client, string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Me);
        request.Headers.Add("Cookie", cookie);
        return client.SendAsync(request);
    }

    private static string Address(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    private static async Task<WebApplication> StartCookieEcho()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.Run(context => context.Response.WriteAsync(context.Request.Headers.Cookie.ToString()));
        await app.StartAsync();
        return app;
    }
}
