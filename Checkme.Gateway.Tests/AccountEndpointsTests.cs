using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Checkme.Gateway.Tests;

/// <summary>CM-091: sign-in, <c>/me</c> and parties of docs/accounts-v1.md, every status of each call.</summary>
public sealed class AccountEndpointsTests : IDisposable
{
    private const string Me = "/accounts/v1/me";
    private const string Parties = "/accounts/v1/parties";
    private readonly AccountsHost _host = new();

    public void Dispose() => _host.Dispose();

    // ---- Sign-in

    [Fact]
    public async Task Test_sign_in_asks_for_a_name_and_leads_back()
    {
        var browser = _host.Browser();

        using var page = await browser.GetAsync("/accounts/v1/signin/test?returnUrl=%2F%23%2Fl%2Fabc%3Fa%3D%22b%22");
        var html = await page.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains("action=\"/accounts/v1/signin/test\"", html);
        Assert.Contains("value=\"/#/l/abc?a=&quot;b&quot;\"", html);

        using var response = await AccountsHost.SignIn(browser, "  Anna ", "/#/l/abc");
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("/#/l/abc", response.Headers.Location?.OriginalString);
        var me = await (await browser.GetAsync(Me)).Json(HttpStatusCode.OK);
        Assert.Equal("Anna", me.GetProperty("displayName").GetString());
    }

    [Theory]
    [InlineData("/", "/")]
    [InlineData("/#/join", "/#/join")]
    [InlineData("/a/b?c=d&e=f#g", "/a/b?c=d&e=f#g")]
    [InlineData("/списък", "/%D1%81%D0%BF%D0%B8%D1%81%D1%8A%D0%BA")]
    [InlineData("", "/")]
    [InlineData("a/b", "/")]
    [InlineData("https://evil.example/", "/")]
    [InlineData("javascript:alert(1)", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("///evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("\\\\evil.example", "/")]
    [InlineData("/\t/evil.example", "/")]
    [InlineData("/\r\n/evil.example", "/")]
    [InlineData(" //evil.example", "/")]
    public async Task An_outside_returnUrl_is_replaced(string returnUrl, string expected)
    {
        var browser = _host.Browser();

        var page = await browser.GetStringAsync($"/accounts/v1/signin/test?returnUrl={Uri.EscapeDataString(returnUrl)}");
        Assert.Contains($"value=\"{WebUtility.HtmlEncode(expected)}\"", page);

        using var response = await AccountsHost.SignIn(browser, "Anna", returnUrl);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task The_same_name_is_the_same_account_also_when_it_signs_in_twice_at_once()
    {
        var browsers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => _host.SignedIn("Anna")));
        var ids = new HashSet<string?>();
        foreach (var browser in browsers)
        {
            ids.Add((await (await browser.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("id").GetString());
        }

        Assert.Single(ids);
        Assert.Equal(1, await _host.WithDatabase(db => db.Accounts.CountAsync()));
    }

    [Fact]
    public async Task Sign_in_needs_a_known_provider_a_form_and_a_name()
    {
        var browser = _host.Browser();

        await (await browser.GetAsync("/accounts/v1/signin/google")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await AccountsHost.SignIn(browser, "  ")).IsProblem(HttpStatusCode.BadRequest, "invalid");
        await (await AccountsHost.SignIn(browser, new string('x', 61))).IsProblem(HttpStatusCode.BadRequest, "invalid");
        await (await browser.PostAsJsonAsync("/accounts/v1/signin/test", new { name = "Anna" })).IsProblem(HttpStatusCode.BadRequest, "invalid");
        Assert.Equal(0, await _host.WithDatabase(db => db.Accounts.CountAsync()));
    }

    // ---- Names (CM-141)

    [Theory]
    [InlineData("Our\nhome")]
    [InlineData("Our\r\nhome")]
    [InlineData("Our\thome")]
    [InlineData("Our\u0085home")]
    [InlineData("Our\u2028home")]
    [InlineData("Our\u2029home")]
    [InlineData("Our\0home")]
    [InlineData("Our \u202Eemoh")]
    [InlineData("Our \u2067home\u2069")]
    [InlineData("\u200FOur home")]
    [InlineData("Our home\u061C")]
    public async Task No_name_breaks_the_line_or_turns_the_direction_of_writing(string name)
    {
        await (await AccountsHost.SignIn(_host.Browser(), name)).IsProblem(HttpStatusCode.BadRequest, "invalid");
        var anna = await _host.SignedIn("Anna");
        var party = $"{Parties}/{(await (await anna.PostAsJsonAsync(Parties, new { name = "Home" })).Json(HttpStatusCode.Created)).GetProperty("id")}";

        await (await anna.PatchAsJsonAsync("/accounts/v1/me", new { displayName = name })).IsProblem(HttpStatusCode.BadRequest, "invalid");
        await (await anna.PostAsJsonAsync(Parties, new { name })).IsProblem(HttpStatusCode.BadRequest, "invalid");
        await (await anna.PatchAsJsonAsync(party, new { name })).IsProblem(HttpStatusCode.BadRequest, "invalid");
        await (await anna.PutAsJsonAsync($"{party}/documents/{Guid.NewGuid()}", new { kind = "store", name, access = "link" }))
            .IsProblem(HttpStatusCode.BadRequest, "invalid");
    }

    [Theory]
    [InlineData("Семейство Иванови")]
    [InlineData("המשפחה שלנו 2")]
    [InlineData("بيتنا")]
    [InlineData("👨‍👩‍👧 & Co. <b>")]
    [InlineData("\n Our home \n")] // trimmed before anything else
    public async Task Every_other_name_is_fine(string name)
    {
        var anna = await _host.SignedIn("Anna");

        var party = await (await anna.PostAsJsonAsync(Parties, new { name })).Json(HttpStatusCode.Created);

        Assert.Equal(name.Trim(), party.GetProperty("name").GetString());
    }

    // ---- Without a session, and paths that do not exist

    [Fact]
    public async Task Without_a_session_every_other_call_is_401()
    {
        var browser = _host.Browser();
        var party = $"{Parties}/{Guid.NewGuid()}";

        await (await browser.GetAsync(Me)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await browser.PatchAsJsonAsync(Me, new { displayName = "Anna" })).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await browser.PostAsJsonAsync(Parties, new { name = "Home" })).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await browser.GetAsync(party)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await browser.PatchAsJsonAsync(party, new { name = "Home" })).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        using var forged = new HttpRequestMessage(HttpMethod.Get, Me);
        forged.Headers.Add("Cookie", "gateway-session=made-up");
        await (await browser.SendAsync(forged)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
    }

    [Fact]
    public async Task An_unknown_accounts_path_is_404_not_the_app_shell()
    {
        var browser = await _host.SignedIn("Anna");

        await (await browser.GetAsync("/accounts/v1/nothing")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await browser.GetAsync("/accounts")).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await browser.GetAsync($"{Parties}/not-a-guid")).IsProblem(HttpStatusCode.NotFound, "not_found");
        Assert.Equal("shell", await browser.GetStringAsync("/somewhere"));
    }

    [Fact]
    public async Task Answers_are_not_cached()
    {
        var browser = await _host.SignedIn("Anna");

        foreach (var path in new[] { Me, "/accounts/v1/providers", "/accounts/v1/signin/test" })
        {
            using var response = await browser.GetAsync(path);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        }
    }

    // ---- /me

    [Fact]
    public async Task Me_is_renamed_and_keeps_the_name_at_the_next_sign_in()
    {
        var browser = await _host.SignedIn("Anna");

        var renamed = await (await browser.PatchAsJsonAsync(Me, new { displayName = " Annie " })).Json(HttpStatusCode.OK);
        Assert.Equal("Annie", renamed.GetProperty("displayName").GetString());

        var elsewhere = await _host.SignedIn("Anna");
        var me = await (await elsewhere.GetAsync(Me)).Json(HttpStatusCode.OK);
        Assert.Equal("Annie", me.GetProperty("displayName").GetString());
        Assert.Equal(renamed.GetProperty("id").GetString(), me.GetProperty("id").GetString());
    }

    // ---- Parties

    [Fact]
    public async Task A_party_is_created_once_read_and_renamed_by_its_owner()
    {
        var browser = await _host.SignedIn("Anna");
        var id = Guid.NewGuid();

        using var response = await browser.PostAsJsonAsync(Parties, new { id, name = " Home " });
        var created = await response.Json(HttpStatusCode.Created);
        Assert.Equal($"{Parties}/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal(id, created.GetProperty("id").GetGuid());
        Assert.Equal("Home", created.GetProperty("name").GetString());
        var member = Assert.Single(created.GetProperty("members").EnumerateArray());
        Assert.Equal("Anna", member.GetProperty("displayName").GetString());
        Assert.Equal("owner", member.GetProperty("role").GetString());

        var renamed = await (await browser.PatchAsJsonAsync($"{Parties}/{id}", new { name = "Cottage" })).Json(HttpStatusCode.OK);
        Assert.Equal("Cottage", renamed.GetProperty("name").GetString());

        // A late retry of the creation does not undo the renaming.
        var repeated = await (await browser.PostAsJsonAsync(Parties, new { id, name = "Home" })).Json(HttpStatusCode.OK);
        Assert.Equal("Cottage", repeated.GetProperty("name").GetString());
        Assert.Equal("Cottage", (await (await browser.GetAsync($"{Parties}/{id}")).Json(HttpStatusCode.OK)).GetProperty("name").GetString());

        // Without an id the gateway chooses one; a person can have several parties.
        await (await browser.PostAsJsonAsync(Parties, new { name = "Shop" })).Json(HttpStatusCode.Created);
        var me = await (await browser.GetAsync(Me)).Json(HttpStatusCode.OK);
        var parties = me.GetProperty("parties").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!);
        Assert.Equal(["Cottage", "Shop"], parties.Keys.Order());
        Assert.Equal(id, parties["Cottage"].GetProperty("id").GetGuid());
        Assert.Equal("owner", parties["Cottage"].GetProperty("role").GetString());
    }

    [Fact]
    public async Task The_same_new_party_sent_many_times_at_once_is_created_once()
    {
        var browser = await _host.SignedIn("Anna");
        var id = Guid.NewGuid();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => browser.PostAsJsonAsync(Parties, new { id, name = "Home" })));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
    }

    [Fact]
    public async Task A_party_of_others_looks_like_one_that_does_not_exist()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var id = Guid.NewGuid();
        await (await anna.PostAsJsonAsync(Parties, new { id, name = "Home" })).Json(HttpStatusCode.Created);

        foreach (var party in new[] { id, Guid.NewGuid() })
        {
            await (await boris.GetAsync($"{Parties}/{party}")).IsProblem(HttpStatusCode.NotFound, "not_found");
            await (await boris.PatchAsJsonAsync($"{Parties}/{party}", new { name = "Mine" })).IsProblem(HttpStatusCode.NotFound, "not_found");
        }

        await (await boris.PostAsJsonAsync(Parties, new { id, name = "Mine" })).IsProblem(HttpStatusCode.Conflict, "party_exists");
        var party2 = await (await anna.GetAsync($"{Parties}/{id}")).Json(HttpStatusCode.OK);
        Assert.Equal("Home", party2.GetProperty("name").GetString());
        Assert.Single(party2.GetProperty("members").EnumerateArray());
    }

    [Fact]
    public async Task A_member_reads_the_party_and_cannot_rename_it()
    {
        var anna = await _host.SignedIn("Anna");
        var boris = await _host.SignedIn("Boris");
        var id = Guid.NewGuid();
        await (await anna.PostAsJsonAsync(Parties, new { id, name = "Home" })).Json(HttpStatusCode.Created);
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        var invitation = await (await anna.PostAsync($"{Parties}/{id}/invitations", null)).Json(HttpStatusCode.Created);
        var token = invitation.GetProperty("token").GetString();
        await (await boris.PostAsJsonAsync("/accounts/v1/invitations/accept", new { token })).Json(HttpStatusCode.OK);

        var party = await (await boris.GetAsync($"{Parties}/{id}")).Json(HttpStatusCode.OK);
        Assert.Equal(["Anna owner", "Boris member"], party.GetProperty("members").EnumerateArray()
            .Select(m => $"{m.GetProperty("displayName").GetString()} {m.GetProperty("role").GetString()}"));
        await (await boris.PatchAsJsonAsync($"{Parties}/{id}", new { name = "Mine" })).IsProblem(HttpStatusCode.Forbidden, "owner_only");
        await (await boris.PostAsJsonAsync(Parties, new { id, name = "Mine" })).IsProblem(HttpStatusCode.Conflict, "party_exists");
    }

    // ---- Bodies

    [Theory]
    [InlineData("POST", Parties, """{"name":""}""")]
    [InlineData("POST", Parties, """{"name":"   "}""")]
    [InlineData("POST", Parties, "{}")]
    [InlineData("POST", Parties, "null")]
    [InlineData("POST", Parties, "")]
    [InlineData("POST", Parties, "[1")]
    [InlineData("POST", Parties, """{"name":5}""")]
    [InlineData("POST", Parties, """{"name":"\ud800"}""")]
    [InlineData("POST", Parties, """{"name":"Home","id":"abc"}""")]
    [InlineData("POST", Parties, """{"name":"Home","id":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("PATCH", Me, "{}")]
    [InlineData("PATCH", Me, """{"displayName":"1234567890123456789012345678901234567890123456789012345678901"}""")]
    [InlineData("PATCH", Parties + "/7d8e1b2a-7f0e-4d5b-9f63-0a8f5f5d2c11", """{"name":null}""")]
    [InlineData("POST", "/accounts/v1/signout", """{"everywhere":"yes"}""")]
    public async Task A_malformed_body_is_400(string method, string path, string body)
    {
        var browser = await _host.SignedIn("Anna");

        using var response = await browser.SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        });

        await response.IsProblem(HttpStatusCode.BadRequest, "invalid");
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(Me)).StatusCode);
    }

    [Fact]
    public async Task A_body_that_is_not_json_is_400()
    {
        var browser = await _host.SignedIn("Anna");

        using var response = await browser.PostAsync(Parties, new StringContent("""{"name":"Home"}""", Encoding.UTF8, "text/plain"));

        await response.IsProblem(HttpStatusCode.BadRequest, "invalid");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_body_over_16_KB_is_413_with_and_without_a_declared_length(bool chunked)
    {
        using var host = new AccountsHost();
        host.UseKestrel(); // the in-memory server has no limit for a body without a length
        var browser = await host.SignedIn("Anna");
        var json = new StringContent($$"""{"name":"{{new string('x', 20_000)}}"}""", Encoding.UTF8, "application/json");
        var form = new FormUrlEncodedContent([new("name", new string('x', 20_000))]);

        foreach (var (path, content) in new (string, HttpContent)[] { (Parties, json), ("/accounts/v1/signin/test", form) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
            if (chunked)
            {
                request.Headers.TransferEncodingChunked = true;
            }

            using var response = await browser.SendAsync(request);
            await response.IsProblem(HttpStatusCode.RequestEntityTooLarge, "too_large");
        }
    }
}
