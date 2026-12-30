using System.Net;
using System.Net.Http.Json;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>CM-139: what a public address asks for: no test settings, the headers of every answer, and who is believed about addresses.</summary>
public sealed class PublicOriginTests : IAsyncLifetime
{
    private const string Csp = "Content-Security-Policy";
    private const string Hsts = "Strict-Transport-Security";

    private FakeService _checkme = null!;

    public async Task InitializeAsync() => _checkme = await FakeService.StartAsync();

    public async Task DisposeAsync() => await _checkme.DisposeAsync();

    // ---- Test settings

    [Theory]
    [InlineData("http://app.example")]
    [InlineData("https://app.example")]
    [InlineData("http://8.8.8.8:8480")]
    [InlineData("http://172.32.0.1")]
    [InlineData("http://100.128.0.1")]
    [InlineData("http://[2001:db8::1]")]
    [InlineData("http://[::ffff:8.8.8.8]")]
    [InlineData("http://localhost.example")]
    [InlineData("http://192.168.1.7.nip.io")]
    public void At_a_public_address_test_sign_in_and_insecure_http_stop_the_start(string origin)
    {
        using var both = new AccountsHost(("Accounts:PublicOrigin", origin));
        var error = Assert.Throws<InvalidOperationException>(() => both.Services);
        Assert.Contains("Accounts:TestSignIn", error.Message);
        Assert.Contains("is a public address", error.Message);
        Assert.False(File.Exists(both.DatabasePath));

        using var insecure = new AccountsHost(("Accounts:PublicOrigin", origin), ("Accounts:TestSignIn", null));
        error = Assert.Throws<InvalidOperationException>(() => insecure.Services);
        Assert.Contains("Accounts:AllowInsecureHttp", error.Message);
        Assert.Contains("is a public address", error.Message);
    }

    /// <summary>CM-141: without the key nothing could be deleted, and strangers are told that it is.</summary>
    [Fact]
    public void At_a_public_address_there_has_to_be_a_key_for_Checkme_API()
    {
        using var host = new AccountsHost(
            ("Accounts:PublicOrigin", "https://app.example"), ("Accounts:AllowInsecureHttp", null), ("Accounts:TestSignIn", null),
            ("Accounts:DefaultPlan", "unlimited"));

        var error = Assert.Throws<InvalidOperationException>(() => host.Services);

        Assert.Contains("Accounts:CheckmeApiKey", error.Message);
        Assert.False(File.Exists(host.DatabasePath));
    }

    [Theory]
    [InlineData("http://localhost:5173")]
    [InlineData("http://127.0.0.1:8480")]
    [InlineData("http://[::1]:8480")]
    [InlineData("http://openclaw-engineering:8480")]
    [InlineData("http://192.168.50.98:8480")]
    [InlineData("http://10.0.0.1")]
    [InlineData("http://172.31.255.1")]
    [InlineData("http://100.101.102.103:8480")]
    [InlineData("http://[fd00::1]")]
    [InlineData("http://nas.local")]
    [InlineData("http://box.home.arpa")]
    public async Task At_a_loopback_or_private_address_they_are_allowed(string origin)
    {
        using var host = new AccountsHost(("Accounts:PublicOrigin", origin));

        using var response = await AccountsHost.SignIn(host.Browser(origin), "Anna");

        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
    }

    // ---- Headers

    [Fact]
    public async Task Every_answer_says_what_a_page_may_do()
    {
        using var host = Host();
        var anna = await host.SignedIn("Anna");
        var party = await CreateParty(anna);

        foreach (var (path, status) in new[]
                 {
                     ("/", 200), ("/index.html", 200), ("/deep/link", 200), ("/business/", 200), ("/accounts/v1/me", 200), (party, 200),
                     ("/accounts/v1/nothing", 404), ("/api/v1/Lists", 404), ($"/api/v2/lists/{Guid.NewGuid()}", 204), ("/health", 204),
                     ("/gateway/health", 200), ($"/parties/{Guid.NewGuid()}/inventory/api/Items", 404),
                 })
        {
            using var response = await anna.GetAsync(path);
            Assert.Equal(status, (int)response.StatusCode);
            var policy = Directives(response);
            Assert.Equal("'none'", policy["default-src"]);
            Assert.Equal("'self' 'wasm-unsafe-eval'", policy["script-src"]);
            Assert.Equal("'self'", policy["connect-src"]);
            Assert.Equal("'self' blob: data:", policy["img-src"]);
            Assert.Equal("'none'", policy["frame-ancestors"]);
            Assert.Equal("'none'", policy["base-uri"]);
            Assert.Equal("same-origin", Header(response, "Referrer-Policy"));
            Assert.Equal("camera=(self), microphone=(), geolocation=(), payment=(), usb=()", Header(response, "Permissions-Policy"));
            Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
            Assert.Null(Header(response, Hsts));
        }
    }

    [Fact]
    public async Task An_answer_with_a_policy_of_its_own_keeps_it()
    {
        using var host = Host();

        using var page = await host.Browser().GetAsync("/accounts/v1/signin/test");

        Assert.Equal("default-src 'none'; form-action 'self'; frame-ancestors 'none'", Header(page, Csp));
        Assert.Equal("same-origin", Header(page, "Referrer-Policy"));
    }

    [Fact]
    public async Task Without_accounts_the_app_may_call_an_inventory_elsewhere()
    {
        using var host = Host(("Accounts:Enabled", null));

        using var response = await host.Browser().GetAsync("/");

        Assert.Equal("'self' http: https:", Directives(response)["connect-src"]);
        Assert.Equal("'self' 'wasm-unsafe-eval'", Directives(response)["script-src"]);
    }

    [Theory]
    [InlineData("https://app.example", true)]
    [InlineData("https://app.example:8443", true)]
    [InlineData("https://localhost:8443", false)]
    public async Task Where_https_is_on_browsers_are_told_to_stay_with_it(string origin, bool expected)
    {
        using var host = Host(("Accounts:PublicOrigin", origin), ("Accounts:AllowInsecureHttp", null), ("Accounts:TestSignIn", null), ("Accounts:CheckmeApiKey", "the-key"));

        // The request comes over http, as from a proxy that ends TLS.
        foreach (var path in new[] { "/", "/accounts/v1/providers", "/api/v1/Lists" })
        {
            using var response = await host.Browser(origin).GetAsync(path);
            Assert.Equal(expected ? "max-age=31536000" : null, Header(response, Hsts));
        }
    }

    // ---- Addresses behind a proxy

    [Theory]
    [InlineData(null, "10.0.0.5", "203.0.113.9", "10.0.0.5")]
    [InlineData("10.0.0.5", "10.0.0.5", "203.0.113.9", "203.0.113.9")]
    [InlineData("10.0.0.5", "10.0.0.6", "203.0.113.9", "10.0.0.6")]
    [InlineData("10.0.0.0/24, ::1", "10.0.0.6", "203.0.113.9", "203.0.113.9")]
    [InlineData("10.0.0.0/24", "10.0.0.6", "198.51.100.1, 203.0.113.9", "203.0.113.9")] // what the client claims itself
    [InlineData("10.0.0.0/24", "10.0.0.6", "198.51.100.1, 203.0.113.9, 10.0.0.7", "203.0.113.9")] // two proxies
    [InlineData("10.0.0.5", "127.0.0.1", "203.0.113.9", "127.0.0.1")] // not even this machine, when it is not named
    public async Task The_address_of_a_client_is_taken_from_configured_proxies_only(string? trusted, string peer, string forwarded, string expected)
    {
        using var host = Host(("Gateway:TrustedProxies", trusted), ("Accounts:Limits:SignInsPerHour", "1"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add(AccountsHost.AddressHeader, peer);
        request.Headers.Add("X-Forwarded-For", forwarded);

        using var response = await host.Browser().SendAsync(request);

        // What Checkme.API counts by is what the gateway found, never what the client wrote.
        Assert.Equal(expected, Assert.Single(_checkme.Calls).Headers["X-Forwarded-For"]);

        // And so do the limits of the gateway: the next sign-in counts for the same client, or not.
        var browser = host.Browser();
        browser.DefaultRequestHeaders.Add(AccountsHost.AddressHeader, peer);
        browser.DefaultRequestHeaders.Add("X-Forwarded-For", forwarded);
        Assert.Equal(HttpStatusCode.SeeOther, (await AccountsHost.SignIn(browser, "Anna")).StatusCode);
        browser.DefaultRequestHeaders.Remove("X-Forwarded-For");
        browser.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.77");
        Assert.Equal(expected == peer ? HttpStatusCode.TooManyRequests : HttpStatusCode.SeeOther, (await AccountsHost.SignIn(browser, "Anna")).StatusCode);
    }

    [Fact]
    public async Task Proxies_can_be_a_list_too()
    {
        using var host = Host(("Gateway:TrustedProxies:0", "10.0.0.5"), ("Gateway:TrustedProxies:1", "10.0.1.0/24"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add(AccountsHost.AddressHeader, "10.0.1.9");
        request.Headers.Add("X-Forwarded-For", "203.0.113.9");
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await host.Browser().SendAsync(request);

        Assert.Equal("203.0.113.9", Assert.Single(_checkme.Calls).Headers["X-Forwarded-For"]);
        Assert.Equal("https", _checkme.Calls[0].Headers["X-Forwarded-Proto"]);
    }

    [Theory]
    [InlineData("proxy.example")]
    [InlineData("10.0.0.0/33")]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    public void A_proxy_that_is_no_address_or_everybody_stops_the_start(string trusted)
    {
        using var host = Host(("Gateway:TrustedProxies", trusted));

        var error = Assert.Throws<InvalidOperationException>(() => host.Services);

        Assert.Contains("Gateway:TrustedProxies", error.Message);
        Assert.Contains(trusted, error.Message);
    }

    // ---- Helpers

    private AccountsHost Host(params (string Key, string? Value)[] settings) =>
        new([("ReverseProxy:Clusters:checkme:Destinations:local:Address", _checkme.Address), .. settings]);

    private static Dictionary<string, string> Directives(HttpResponseMessage response) => Header(response, Csp)!
        .Split(';', StringSplitOptions.TrimEntries).ToDictionary(d => d.Split(' ')[0], d => d.Split(' ', 2)[1]);

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values) ? Assert.Single(values) : null;
}
