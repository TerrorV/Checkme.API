using System.Net;
using System.Net.Http.Json;
using System.Text;
using Checkme.Accounts;
using Microsoft.AspNetCore.Authentication.Facebook;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.Gateway.Tests;

/// <summary>CM-095: sign-in with real providers, against a fake OpenID Connect provider on a socket and a fake Facebook.</summary>
public sealed class ProviderSignInTests : IAsyncLifetime
{
    private const string Me = "/accounts/v1/me";
    private const string Public = "https://app.example";

    private FakeProvider _provider = null!;

    public async Task InitializeAsync() => _provider = await FakeProvider.Start();

    public async Task DisposeAsync() => await _provider.DisposeAsync();

    // ---- The way there and back

    [Fact]
    public async Task Signing_in_leads_back_to_where_it_began_and_keeps_subject_and_name_only()
    {
        using var host = Host();
        var browser = new TestBrowser(host);

        using var back = await browser.SignIn("google", "/?a=b#/s/42");

        Assert.Equal("/?a=b#/s/42", Location(back));
        Assert.True(back.Headers.CacheControl?.NoStore);
        var me = await (await browser.Get(Me)).Json(HttpStatusCode.OK);
        Assert.Equal("Zlatomira Petrova", me.GetProperty("displayName").GetString());
        var account = await host.WithDatabase(db => db.Accounts.SingleAsync());
        Assert.Equal((_provider.Address, "subject-1", "Zlatomira Petrova"), (account.Provider, account.Subject, account.DisplayName));

        await host.WithDatabase(db => db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE)"));
        SqliteConnection.ClearAllPools();
        var bytes = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(host.DatabasePath));
        Assert.Contains("Zlatomira", bytes);
        Assert.DoesNotContain("mail.example", bytes);
        Assert.All(_provider.Secrets, secret => Assert.DoesNotContain(secret, bytes));
    }

    [Fact]
    public async Task The_provider_is_asked_for_a_code_with_pkce_and_for_no_more_than_the_name()
    {
        using var host = Host();
        using var back = await new TestBrowser(host).SignIn("google");

        var asked = _provider.LastAuthorization;
        Assert.Equal("code", asked["response_type"]);
        Assert.Equal("openid profile", asked["scope"]);
        Assert.Equal("S256", asked["code_challenge_method"]);
        Assert.Equal(FakeProvider.ClientId, asked["client_id"]);
        Assert.Equal($"{AccountsHost.Origin}/accounts/v1/signin/google/callback", asked["redirect_uri"]);
        Assert.NotEmpty(asked["nonce"]);
        Assert.DoesNotContain("client_secret", asked.Keys);
        Assert.DoesNotContain("response_mode", asked.Keys);
    }

    [Fact]
    public async Task Coming_again_is_the_same_account_and_keeps_the_name_chosen_here()
    {
        using var host = Host();
        var phone = new TestBrowser(host);
        using var first = await phone.SignIn("google");
        using var renamed = await phone.Client.SendAsync(phone.Request(HttpMethod.Patch, Me, JsonContent.Create(new { displayName = "Zlati" })));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        _provider.Name = "Zlatomira Ivanova";

        var laptop = new TestBrowser(host);
        using var second = await laptop.SignIn("google");

        var me = await (await laptop.Get(Me)).Json(HttpStatusCode.OK);
        Assert.Equal("Zlati", me.GetProperty("displayName").GetString());
        Assert.Equal(1, await host.WithDatabase(db => db.Accounts.CountAsync()));
        Assert.Equal(2, await host.WithDatabase(db => db.Sessions.CountAsync()));
    }

    [Fact]
    public async Task Signing_in_again_ends_the_session_this_browser_had()
    {
        using var host = Host();
        var browser = new TestBrowser(host);
        using var first = await browser.SignIn("google");
        var old = browser.Cookies["gateway-session"];
        _provider.Subject = "subject-2";

        using var second = await browser.SignIn("google");

        Assert.NotEqual(old, browser.Cookies["gateway-session"]);
        Assert.Equal(1, await host.WithDatabase(db => db.Sessions.CountAsync()));
        Assert.Equal(HttpStatusCode.OK, (await browser.Get(Me)).StatusCode);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    public async Task An_outside_return_address_leads_to_the_start_of_the_app(string returnUrl)
    {
        using var host = Host();

        using var back = await new TestBrowser(host).SignIn("google", returnUrl);

        Assert.Equal("/", Location(back));
    }

    [Theory]
    [InlineData(null, false, "New member")]
    [InlineData("  ", true, "New member")]
    [InlineData("zlatomira@mail.example", true, "New member")]
    [InlineData("Zlatomira", false, "Zlatomira")]
    [InlineData("  Zlatomira ", true, "Zlatomira")]
    [InlineData("Zla\r\ntomira\u202E", true, "Zla  tomira")]
    [InlineData("\u200F\n", true, "New member")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789", true, "012345678901234567890123456789012345678901234567890123456789")]
    [InlineData("01234567890123456789012345678901234567890123456789012345678😀", true, "01234567890123456789012345678901234567890123456789012345678")]
    public async Task The_first_display_name_fits_and_is_no_email_address(string? name, bool inIdToken, string expected)
    {
        _provider.Name = name;
        _provider.NameInIdToken = inIdToken;
        using var host = Host();
        var browser = new TestBrowser(host);

        using var back = await browser.SignIn("google");

        var me = await (await browser.Get(Me)).Json(HttpStatusCode.OK);
        Assert.Equal(expected, me.GetProperty("displayName").GetString());
    }

    // ---- Who is who

    [Fact]
    public async Task The_same_subject_from_two_issuers_is_two_accounts()
    {
        await using var other = await FakeProvider.Start();
        using var host = Host(Provider("okta", other));
        var anna = new TestBrowser(host);
        var boris = new TestBrowser(host);

        using var first = await anna.SignIn("google");
        using var second = await boris.SignIn("okta");

        var ids = new HashSet<string?>();
        foreach (var browser in new[] { anna, boris })
        {
            ids.Add((await (await browser.Get(Me)).Json(HttpStatusCode.OK)).GetProperty("id").GetString());
        }

        Assert.Equal(2, ids.Count);
        var accounts = await host.WithDatabase(db => db.Accounts.Select(a => new { a.Provider, a.Subject }).ToListAsync());
        Assert.Equal(
            new[] { _provider.Address, other.Address }.Order(),
            accounts.Select(a => a.Provider).Order());
        Assert.All(accounts, a => Assert.Equal("subject-1", a.Subject));
    }

    [Fact]
    public async Task Another_issuer_configured_under_an_old_name_does_not_get_the_old_accounts()
    {
        using var host = Host();
        using var first = await new TestBrowser(host).SignIn("google");
        await using var other = await FakeProvider.Start();

        using var changed = host.Create([("Accounts:TestSignIn", null), .. Provider("google", other)]);
        using var second = await new TestBrowser(host, changed).SignIn("google");

        Assert.Equal(2, await host.WithDatabase(db => db.Accounts.CountAsync()));
    }

    // ---- What must not work

    [Fact]
    public async Task A_cancelled_sign_in_leads_back_without_a_session()
    {
        _provider.Error = "access_denied";
        using var host = Host();
        var browser = new TestBrowser(host);

        using var back = await browser.SignIn("google", "/?a=b#/s/42");

        Assert.Equal("/?a=b&signin=cancelled#/s/42", Location(back));
        await NobodyCameIn(host, browser);
        Assert.DoesNotContain("/token", _provider.Calls);
        Assert.Contains(host.Log.Entries, e => e.StartsWith("Information Checkme.Gateway.Accounts: Sign-in with google was cancelled"));
    }

    [Fact]
    public async Task Cancelling_keeps_the_session_this_browser_has()
    {
        using var host = Host();
        var browser = new TestBrowser(host);
        using var first = await browser.SignIn("google");
        _provider.Error = "access_denied";

        using var back = await browser.SignIn("google");

        Assert.Equal(HttpStatusCode.OK, (await browser.Get(Me)).StatusCode);
    }

    [Fact]
    public async Task An_error_of_the_provider_is_a_failed_sign_in()
    {
        _provider.Error = "temporarily_unavailable";
        using var host = Host();
        var browser = new TestBrowser(host);

        using var back = await browser.SignIn("google", "/#/s/42");

        Assert.Equal("/?signin=failed#/s/42", Location(back));
        await NobodyCameIn(host, browser);
        Assert.Contains(host.Log.Entries, e => e.StartsWith("Warning Checkme.Gateway.Accounts: Sign-in with google failed: temporarily_unavailable"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("made up")]
    [InlineData("changed")]
    [InlineData("of another provider")]
    public async Task A_wrong_state_signs_nobody_in(string kind)
    {
        await using var other = await FakeProvider.Start();
        using var host = Host(Provider("okta", other));
        var browser = new TestBrowser(host);
        var callback = await browser.ToCallback("google", "/#/s/42");
        var query = QueryHelpers.ParseQuery(new Uri(callback).Query).ToDictionary(p => p.Key, p => (string?)p.Value.ToString());
        query["state"] = kind switch
        {
            "missing" => null,
            "made up" => "made-up",
            "changed" => Flip(query["state"]!),
            _ => QueryHelpers.ParseQuery(new Uri(await browser.ToCallback("okta")).Query)["state"].ToString(),
        };

        using var back = await browser.Get(QueryHelpers.AddQueryString("/accounts/v1/signin/google/callback", query));

        // Without its state nobody knows where the browser came from.
        Assert.Equal("/?signin=failed", Location(back));
        await NobodyCameIn(host, browser);
        Assert.DoesNotContain("/token", _provider.Calls);
    }

    [Fact]
    public async Task A_state_begun_in_another_browser_signs_nobody_in()
    {
        using var host = Host();
        var callback = await new TestBrowser(host).ToCallback("google");
        var victim = new TestBrowser(host);

        using var back = await victim.Get(new Uri(callback).PathAndQuery);

        Assert.Equal("/?signin=failed", Location(back));
        await NobodyCameIn(host, victim);
        Assert.DoesNotContain("/token", _provider.Calls);
    }

    [Fact]
    public async Task A_callback_works_once()
    {
        using var host = Host();
        var browser = new TestBrowser(host);
        var callback = new Uri(await browser.ToCallback("google")).PathAndQuery;
        using var first = await browser.Get(callback);
        Assert.Equal("/", Location(first));

        using var second = await browser.Get(callback);

        Assert.Equal("/?signin=failed", Location(second));
        Assert.Equal(1, await host.WithDatabase(db => db.Sessions.CountAsync()));
    }

    [Theory]
    [InlineData("nonce")]
    [InlineData("nonce of another sign-in")]
    [InlineData("audience")]
    [InlineData("key")]
    [InlineData("client secret")]
    public async Task A_wrong_token_signs_nobody_in(string wrong)
    {
        using var host = Host(wrong == "client secret" ? [("Accounts:Providers:google:ClientSecret", "old-secret")] : []);
        var browser = new TestBrowser(host);
        switch (wrong)
        {
            case "nonce":
                _provider.WrongNonce = "made-up";
                break;
            case "nonce of another sign-in":
                // A real one of this gateway, but begun by someone else.
                await new TestBrowser(host).ToCallback("google");
                _provider.WrongNonce = _provider.LastAuthorization["nonce"];
                break;
            case "audience":
                _provider.WrongAudience = "another-app";
                break;
            case "key":
                _provider.WrongKey = true;
                break;
        }

        using var back = await browser.SignIn("google", "/#/s/42");

        Assert.Equal("/?signin=failed#/s/42", Location(back));
        await NobodyCameIn(host, browser);
        // The token was asked for, so it is the token that was refused; the log says why.
        Assert.Contains("/token", _provider.Calls);
        var reason = wrong switch
        {
            "client secret" => "invalid_client",
            "audience" => "IDX10214",
            "key" => "IDX10511",
            _ => "IDX21323",
        };
        Assert.Contains(host.Log.Entries, e => e.StartsWith($"Warning Checkme.Gateway.Accounts: Sign-in with google failed: {reason}"));
    }

    [Fact]
    public async Task A_provider_that_cannot_be_reached_stops_neither_the_start_nor_the_app()
    {
        using var host = Host(("Accounts:Providers:google:Authority", "http://127.0.0.1:1"));
        var browser = new TestBrowser(host);

        using var back = await browser.Get("/accounts/v1/signin/google?returnUrl=%2F%23%2Fs%2F42");

        Assert.Equal("/?signin=failed#/s/42", Location(back));
        Assert.Equal(HttpStatusCode.OK, (await browser.Get("/accounts/v1/providers")).StatusCode);
    }

    [Fact]
    public async Task Only_a_redirect_to_the_callback_of_a_configured_provider_is_answered()
    {
        using var host = Host();
        var browser = new TestBrowser(host);
        await (await browser.Get("/accounts/v1/signin/okta")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await browser.Get("/accounts/v1/signin/okta/callback?code=a&state=b")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await browser.Get("/accounts/v1/signin/test")).IsProblem(HttpStatusCode.NotFound, "not_found");

        var callback = new Uri(await browser.ToCallback("google"));
        using var posted = await browser.Client.SendAsync(browser.Request(
            HttpMethod.Post, callback.AbsolutePath, new StringContent(callback.Query[1..], Encoding.UTF8, "application/x-www-form-urlencoded")));
        Assert.False(posted.IsSuccessStatusCode);
        await NobodyCameIn(host, browser);

        // The framework's sign-out addresses are the app's own paths here.
        foreach (var path in new[] { "/signout-oidc", "/signout-callback-oidc", "/signin-oidc" })
        {
            Assert.Equal("shell", await (await browser.Get(path)).Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Rule5_going_to_the_provider_and_coming_back_are_counted()
    {
        using var host = Host(("Accounts:RateLimit:PermitLimit", "2"));
        var browser = new TestBrowser(host);
        using var back = await browser.SignIn("google");
        Assert.Equal("/", Location(back));

        await (await browser.Get("/accounts/v1/signin/google/callback?code=a&state=b")).IsProblem(HttpStatusCode.TooManyRequests, "rate_limited");
        await (await browser.Get("/accounts/v1/signin/google")).IsProblem(HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.Equal(HttpStatusCode.OK, (await browser.Get(Me)).StatusCode);
    }

    // ---- As in production: https

    [Fact]
    public async Task Behind_a_proxy_the_public_address_is_used_and_every_cookie_is_secure()
    {
        _provider.Issuer = "https://idp.example";
        using var host = Host(("Accounts:PublicOrigin", Public), ("Accounts:CheckmeApiKey", "the-key"), ("Accounts:AllowInsecureHttp", null), ("Accounts:Providers:google:Authority", "https://idp.example"));
        var browser = new TestBrowser(host);

        using var there = await browser.Get("/accounts/v1/signin/google");

        var asked = QueryHelpers.ParseQuery(new Uri(Location(there)).Query);
        Assert.Equal($"{Public}/accounts/v1/signin/google/callback", asked["redirect_uri"].ToString());
        var cookies = there.Headers.GetValues("Set-Cookie").ToList();
        Assert.Equal(2, cookies.Count);
        Assert.All(cookies, cookie =>
        {
            Assert.Contains("; secure", cookie);
            Assert.Contains("; samesite=lax", cookie);
            Assert.Contains("; httponly", cookie);
            Assert.Contains("; path=/accounts/v1/signin/google/callback", cookie);
        });

        using var back = await browser.SignIn("google", "/#/s/42", at: _provider);
        Assert.Equal("/#/s/42", Location(back));
        Assert.StartsWith("__Host-gateway-session=", Assert.Single(back.Headers.GetValues("Set-Cookie"), c => c.Contains("session=")));
        Assert.Equal(HttpStatusCode.OK, (await browser.Get(Me)).StatusCode);
    }

    // ---- Facebook

    [Fact]
    public async Task Facebook_signs_in_with_the_id_and_the_name_and_asks_for_no_email_address()
    {
        using var host = Host([("Accounts:PublicOrigin", Public), ("Accounts:CheckmeApiKey", "the-key"), ("Accounts:AllowInsecureHttp", null), ("Accounts:Providers:google:Authority", "https://idp.example"), .. Facebook()]);
        var browser = new TestBrowser(host);

        using var there = await browser.Get("/accounts/v1/signin/facebook?returnUrl=%2F%23%2Fs%2F42");
        var address = new Uri(Location(there));
        Assert.Equal("www.facebook.com", address.Host);
        using var back = await browser.Get(new Uri(await FakeProvider.Follow(address, _provider)).PathAndQuery);

        Assert.Equal("/#/s/42", Location(back));
        Assert.Equal("public_profile", _provider.LastAuthorization["scope"]);
        Assert.Equal($"{Public}/accounts/v1/signin/facebook/callback", _provider.LastAuthorization["redirect_uri"]);
        var account = await host.WithDatabase(db => db.Accounts.SingleAsync());
        Assert.Equal(("facebook", "subject-1", "Zlatomira Petrova"), (account.Provider, account.Subject, account.DisplayName));
        Assert.Equal(HttpStatusCode.OK, (await browser.Get(Me)).StatusCode);
    }

    [Fact]
    public async Task Facebook_cancelled_or_with_a_wrong_state_signs_nobody_in()
    {
        _provider.Error = "access_denied";
        using var host = Host(Facebook());
        var browser = new TestBrowser(host);
        using var there = await browser.Get("/accounts/v1/signin/facebook?returnUrl=%2F%23%2Fs%2F42");
        var callback = new Uri(await FakeProvider.Follow(new Uri(Location(there)), _provider)).PathAndQuery;

        using var foreign = await new TestBrowser(host).Get(callback);
        Assert.Equal("/?signin=failed#/s/42", Location(foreign));
        using var madeUp = await browser.Get("/accounts/v1/signin/facebook/callback?code=a&state=b");
        Assert.Equal("/?signin=failed", Location(madeUp));
        using var cancelled = await browser.Get(callback);
        Assert.Equal("/?signin=cancelled#/s/42", Location(cancelled));

        await NobodyCameIn(host, browser);
    }

    // ---- Configuration

    [Fact]
    public async Task The_providers_are_listed_with_their_names_and_no_more()
    {
        using var host = Host([.. Facebook(), .. Provider("okta", _provider), ("Accounts:Providers:okta:DisplayName", "Work account")]);

        var body = await (await new TestBrowser(host).Get("/accounts/v1/providers")).Content.ReadAsStringAsync();

        Assert.Equal(
            """[{"name":"facebook","displayName":"Facebook"},{"name":"google","displayName":"Google"},{"name":"okta","displayName":"Work account"}]""",
            body);
        Assert.Empty(_provider.Calls);
    }

    [Theory]
    [InlineData("Accounts:Providers:google:Authority", null, "Accounts:Providers:google:Authority")]
    [InlineData("Accounts:Providers:google:Authority", "accounts.google.com", "Accounts:Providers:google:Authority")]
    [InlineData("Accounts:Providers:google:Authority", "http://idp.example", "Accounts:Providers:google:Authority")]
    [InlineData("Accounts:Providers:google:Authority", "https://idp.example/?a=b", "Accounts:Providers:google:Authority")]
    [InlineData("Accounts:Providers:google:ClientId", null, "Accounts:Providers:google:ClientId")]
    [InlineData("Accounts:Providers:google:ClientSecret", " ", "Accounts:Providers:google:ClientSecret")]
    [InlineData("Accounts:Providers:test:ClientId", "abc", "'test' is taken")]
    [InlineData("Accounts:Providers:My Idp:ClientId", "abc", "a provider's name")]
    [InlineData("Accounts:Providers:facebook:Authority", "https://www.facebook.com", "Facebook has none")]
    public void A_provider_configured_wrongly_stops_the_start(string key, string? value, string message)
    {
        using var host = Host(
            ("Accounts:PublicOrigin", Public), ("Accounts:CheckmeApiKey", "the-key"), ("Accounts:AllowInsecureHttp", null),
            ("Accounts:Providers:google:Authority", "https://idp.example"), (key, value));

        var error = Assert.Throws<InvalidOperationException>(() => host.Browser());

        Assert.Contains(message, error.Message);
        Assert.DoesNotContain(FakeProvider.ClientSecret, error.Message);
        Assert.False(File.Exists(host.DatabasePath));
    }

    [Fact]
    public async Task Too_many_sign_ins_from_one_address_lead_back_to_the_app_and_make_no_account()
    {
        using var host = Host(("Accounts:Limits:NewAccountsPerHour", "1"));
        using var first = await new TestBrowser(host).SignIn("google");
        Assert.Equal("/", Location(first));
        _provider.Subject = "subject-2";
        var browser = new TestBrowser(host);

        using var refused = await browser.SignIn("google", "/?a=b#/s/42");

        Assert.Equal("/?a=b&signin=failed#/s/42", Location(refused));
        Assert.DoesNotContain("gateway-session", browser.Cookies.Keys);
        Assert.Equal(1, await host.WithDatabase(db => db.Accounts.CountAsync()));
    }

    // ---- Rule 6: the log

    [Fact]
    public async Task Rule6_a_log_at_trace_holds_nothing_of_the_person_and_no_token()
    {
        using var host = Host(Facebook());
        host.UseKestrel(); // the real server, so that its own log is looked at too
        var browser = new TestBrowser(host);
        using var signedIn = await browser.SignIn("google");
        var session = browser.Cookies["gateway-session"];
        // Failures, whose exceptions quote the provider.
        _provider.WrongNonce = "made-up-nonce";
        using var wrongNonce = await browser.SignIn("google");
        _provider.WrongNonce = null;
        _provider.WrongAudience = "another-app";
        using var wrongAudience = await browser.SignIn("google");
        _provider.Error = "server_error";
        using var refused = await browser.SignIn("google");
        _provider.Error = null;
        using var facebook = await browser.SignIn("facebook", at: _provider);
        Assert.Equal("/", Location(facebook));

        // The addresses of the callbacks are left out here: they hold the code and the state, as the contract says.
        var log = string.Join('\n', host.Log.Entries.Where(e => !e.Contains("Microsoft.AspNetCore.Hosting.Diagnostics")));
        foreach (var secret in _provider.Secrets.Concat(
            ["Zlatomira", "subject-1", "mail.example", "made-up-nonce", FakeProvider.ClientSecret, session, browser.Cookies["gateway-session"], "gateway-session"]))
        {
            Assert.DoesNotContain(secret, log, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("signed in with google", log);
        Assert.Contains("signed in with facebook", log);
        Assert.Contains("Sign-in with google failed: server_error", log);

        // In the addresses there is no token, no name and no session either.
        var everything = string.Join('\n', host.Log.Entries);
        foreach (var secret in new[] { "Zlatomira Petrova", "subject-1", "eyJ", FakeProvider.ClientSecret, session })
        {
            Assert.DoesNotContain(secret, everything);
        }
    }

    // ---- Help

    private AccountsHost Host(params (string Key, string? Value)[] settings) => new(
        services =>
        {
            // Every call of the gateway to a provider named by a made-up or real host ends at the fake one.
            services.ConfigureAll<FacebookOptions>(options => options.BackchannelHttpHandler = _provider.Backchannel());
            services.ConfigureAll<OpenIdConnectOptions>(options =>
            {
                if (options.Authority == "https://idp.example")
                {
                    options.BackchannelHttpHandler = _provider.Backchannel();
                }
            });
        },
        [("Accounts:TestSignIn", null), .. Provider("google", _provider), .. settings]);

    private static (string, string?)[] Provider(string name, FakeProvider provider) =>
    [
        ($"Accounts:Providers:{name}:Authority", provider.Address),
        ($"Accounts:Providers:{name}:ClientId", FakeProvider.ClientId),
        ($"Accounts:Providers:{name}:ClientSecret", FakeProvider.ClientSecret),
    ];

    private static (string, string?)[] Facebook() =>
    [
        ("Accounts:Providers:facebook:ClientId", FakeProvider.ClientId),
        ("Accounts:Providers:facebook:ClientSecret", FakeProvider.ClientSecret),
    ];

    private static async Task NobodyCameIn(AccountsHost host, TestBrowser browser)
    {
        Assert.DoesNotContain(browser.Cookies.Keys, name => name.EndsWith("gateway-session"));
        await (await browser.Get(Me)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        Assert.Equal(0, await host.WithDatabase(db => db.Accounts.CountAsync()));
        Assert.Equal(0, await host.WithDatabase(db => db.Sessions.CountAsync()));
    }

    private static string Flip(string state) => state[..^10] + (state[^10] == 'A' ? 'B' : 'A') + state[^9..];

    private static string Location(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    /// <summary>
    /// A browser at the public address. It keeps cookies by hand: the framework's container goes by the clock and by the
    /// address of the socket, and neither is what the gateway believes in here.
    /// </summary>
    private sealed class TestBrowser(AccountsHost host, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? gateway = null)
    {
        public HttpClient Client { get; } = host.Browser(handleCookies: false, gateway: gateway);

        public Dictionary<string, string> Cookies { get; } = [];

        public HttpRequestMessage Request(HttpMethod method, string path, HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, path) { Content = content };
            if (Cookies.Count > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", Cookies.Select(c => $"{c.Key}={c.Value}")));
            }

            return request;
        }

        public async Task<HttpResponseMessage> Get(string path)
        {
            var response = await Client.SendAsync(Request(HttpMethod.Get, path));
            foreach (var cookie in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
            {
                var pair = cookie.Split(';')[0].Split('=', 2);
                if (pair[1].Length == 0)
                {
                    Cookies.Remove(pair[0]);
                }
                else
                {
                    Cookies[pair[0]] = pair[1];
                }
            }

            return response;
        }

        /// <summary>To the provider and up to its redirect back, whose address is returned.</summary>
        public async Task<string> ToCallback(string provider, string returnUrl = "/", FakeProvider? at = null)
        {
            using var there = await Get($"/accounts/v1/signin/{provider}?returnUrl={Uri.EscapeDataString(returnUrl)}");
            return await FakeProvider.Follow(new Uri(Location(there)), at);
        }

        public async Task<HttpResponseMessage> SignIn(string provider, string returnUrl = "/", FakeProvider? at = null) =>
            await Get(new Uri(await ToCallback(provider, returnUrl, at)).PathAndQuery);
    }
}
