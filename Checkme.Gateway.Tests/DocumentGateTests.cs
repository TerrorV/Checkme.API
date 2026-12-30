using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Checkme.Gateway.Tests.DocumentRegistryTests;

namespace Checkme.Gateway.Tests;

/// <summary>
/// The real gateway on a real socket in front of the real Checkme.API, with one list and one store of each access.
/// Anna and Boris share the business the documents belong to, Stefan is staff of it, Mallory has a party of their own, a guest has no account.
/// </summary>
public sealed class ForwardingFixture : IAsyncLifetime
{
    public static readonly string[] Accesses = ["members", "link", "ended", "unregistered"];
    private CheckmeApiProcess? _api;
    private AccountsHost? _host;

    public AccountsHost Host => _host!;

    public HttpClient Api => _api!.Client;

    public Dictionary<string, HttpClient> Callers { get; } = [];

    /// <summary>By collection and access, e.g. <c>lists members</c>.</summary>
    public Dictionary<string, Guid> Documents { get; } = [];

    public string Party { get; private set; } = "";

    public string OtherParty { get; private set; } = "";

    public async Task InitializeAsync()
    {
        _api = await CheckmeApiProcess.StartAsync();
        _host = new AccountsHost(("ReverseProxy:Clusters:checkme:Destinations:local:Address", _api.Address));
        _host.UseKestrel();
        var anna = await _host.SignedIn("Anna");
        Callers["owner"] = anna;
        Callers["member"] = await _host.SignedIn("Boris");
        Callers["staff"] = await _host.SignedIn("Stefan");
        Callers["other account"] = await _host.SignedIn("Mallory");
        Callers["guest"] = _host.Browser();
        Party = await CreateParty(anna, "business");
        OtherParty = await CreateParty(Callers["other account"]);
        await Join(anna, Callers["member"], Party);
        await Join(anna, Callers["staff"], Party, "staff");

        foreach (var access in Accesses)
        {
            foreach (var collection in new[] { "lists", "stores" })
            {
                Documents[$"{collection} {access}"] = await Create(collection, access);
            }
        }
    }

    /// <summary>A document with something in it, version 1. An ended one was open to everyone before.</summary>
    public async Task<Guid> Create(string collection, string access)
    {
        var id = Guid.NewGuid();
        await (await Api.PostAsJsonAsync($"/api/v2/{collection}", new { id, name = "Shop" })).Json(HttpStatusCode.Created);
        if (collection == "lists")
        {
            Assert.Equal(HttpStatusCode.Created, (await Api.PutAsync($"/api/v2/lists/{id}/pictures/{Picture}", PictureBody())).StatusCode);
        }

        Assert.Equal(1, (await (await Api.PostAsync($"/api/v2/{collection}/{id}/ops", Ops(collection))).Json(HttpStatusCode.OK)).GetProperty("version").GetInt32());
        if (access != "unregistered")
        {
            await Register(id, collection, access == "ended" ? "link" : access);
        }

        if (access == "ended")
        {
            Assert.Equal(HttpStatusCode.NoContent, (await Callers["owner"].DeleteAsync($"{Party}/documents/{id}")).StatusCode);
        }

        return id;
    }

    public async Task Register(Guid id, string collection, string access)
    {
        var document = new { kind = collection.TrimEnd('s'), name = "Ours", access, feedsInventory = false };
        Assert.True((await Put(Callers["owner"], Party, id, document)).IsSuccessStatusCode);
    }

    /// <summary>Every list has this one.</summary>
    public static readonly Guid Picture = Guid.NewGuid();

    public static HttpContent PictureBody() =>
        new ByteArrayContent(Convert.FromBase64String("UklGRh4AAABXRUJQVlA4TBEAAAAvA4AAAAdQjyIXpf+BiOh/AAA="));

    /// <summary>A batch of one op that adds something, new each time.</summary>
    public static HttpContent Ops(string collection) => JsonContent.Create(new
    {
        ops = new[]
        {
            collection == "lists"
                ? (object)new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = $"Milk {Guid.NewGuid()}" }
                : new { opId = Guid.NewGuid(), type = "addSection", sectionId = Guid.NewGuid(), name = $"Dairy {Guid.NewGuid()}" },
        },
    });

    /// <summary>As Checkme.API has it, past the gateway.</summary>
    public async Task<int> Version(string collection, Guid id) =>
        (await (await Api.GetAsync($"/api/v2/{collection}/{id}")).Json(HttpStatusCode.OK)).GetProperty("version").GetInt32();

    public Task DisposeAsync()
    {
        _host?.Dispose();
        _api?.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>CM-093: who reaches which list and store ("Forwarded calls" of docs/accounts-v1.md).</summary>
public sealed class DocumentGateTests(ForwardingFixture fixture) : IClassFixture<ForwardingFixture>
{
    /// <summary>Every call of Checkme.API to a document that exists.</summary>
    private static readonly string[] Calls =
    [
        "GET /api/v2/lists/{id}",
        "POST /api/v2/lists/{id}/ops",
        "GET /api/v2/lists/{id}/changes",
        "GET /api/v2/lists/{id}/events",
        "PUT /api/v2/lists/{id}/pictures/{pictureId}",
        "GET /api/v2/lists/{id}/pictures/{pictureId}",
        "GET /api/v2/stores/{id}",
        "POST /api/v2/stores/{id}/ops",
    ];

    private static readonly string[] CreatingCalls = ["POST /api/v2/lists", "POST /api/v2/stores"];

    public static TheoryData<string, string, string, HttpStatusCode> Table()
    {
        var table = new TheoryData<string, string, string, HttpStatusCode>();
        foreach (var access in ForwardingFixture.Accesses)
        {
            foreach (var caller in new[] { "owner", "member", "staff", "other account", "guest" })
            {
                foreach (var call in Calls)
                {
                    table.Add(access, caller, call, (access, caller) switch
                    {
                        ("ended", _) => HttpStatusCode.NotFound,
                        ("members", "staff" or "other account") => HttpStatusCode.NotFound,
                        ("members", "guest") => HttpStatusCode.Unauthorized,
                        _ => HttpStatusCode.OK,
                    });
                }
            }
        }

        return table;
    }

    [Theory]
    [MemberData(nameof(Table))]
    public async Task A_document_opens_to_those_it_is_for(string access, string caller, string call, HttpStatusCode expected)
    {
        var (method, path) = (call.Split(' ')[0], call.Split(' ')[1]);
        var collection = path.Split('/')[3];
        var id = fixture.Documents[$"{collection} {access}"];
        var before = await fixture.Version(collection, id);
        var pictureId = method == "PUT" ? Guid.NewGuid() : ForwardingFixture.Picture;
        using var request = new HttpRequestMessage(new HttpMethod(method), path.Replace("{id}", id.ToString()).Replace("{pictureId}", pictureId.ToString()) + (path.EndsWith("changes") ? "?since=0" : ""));
        if (method == "POST")
        {
            request.Content = ForwardingFixture.Ops(collection);
        }
        else if (method == "PUT")
        {
            request.Content = ForwardingFixture.PictureBody();
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await fixture.Callers[caller].SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

        if (expected != HttpStatusCode.OK)
        {
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            await response.IsProblem(expected, expected == HttpStatusCode.Unauthorized ? "signed_out" : "not_found");
        }
        else if (path.EndsWith("events"))
        {
            Assert.Equal(expected, response.StatusCode);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
            Assert.Equal("event: version", await reader.ReadLineAsync(timeout.Token));
            Assert.Equal($"data: {{\"version\":{before}}}", await reader.ReadLineAsync(timeout.Token));
        }
        else if (path.Contains("/pictures/"))
        {
            Assert.Equal(method == "PUT" ? HttpStatusCode.Created : HttpStatusCode.OK, response.StatusCode);
            if (method == "GET")
            {
                Assert.Equal("image/webp", response.Content.Headers.ContentType?.ToString());
                Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            }
        }
        else
        {
            var version = (await response.Json(expected)).GetProperty("version").GetInt32();
            Assert.Equal(method == "POST" ? before + 1 : before, version);
        }

        Assert.Equal(method == "POST" && expected == HttpStatusCode.OK ? before + 1 : before, await fixture.Version(collection, id));
        if (method == "PUT")
        {
            using var stored = await fixture.Api.GetAsync($"/api/v2/lists/{id}/pictures/{pictureId}");
            Assert.Equal(expected == HttpStatusCode.OK ? HttpStatusCode.OK : HttpStatusCode.NotFound, stored.StatusCode);
        }
    }

    [Fact]
    public async Task The_table_has_every_call_of_the_API()
    {
        var api = await (await fixture.Callers["guest"].GetAsync("/openapi/v2.json")).Json(HttpStatusCode.OK);
        var published = api.GetProperty("paths").EnumerateObject()
            .Where(path => path.Name.StartsWith("/api/v2/"))
            .SelectMany(path => path.Value.EnumerateObject().Select(call =>
                $"{call.Name.ToUpperInvariant()} {path.Name.Replace("{listId}", "{id}").Replace("{storeId}", "{id}")}"));

        Assert.Equal(Calls.Concat(CreatingCalls).Order(), published.Order());
    }

    // ---- Creating

    [Theory]
    [InlineData("lists")]
    [InlineData("stores")]
    public async Task Creating_needs_a_session_and_an_id_registered_to_a_party_of_the_caller(string collection)
    {
        var id = Guid.NewGuid();
        await Refused("owner", id, HttpStatusCode.Forbidden, "not_registered");
        await fixture.Register(id, collection, "link");
        await Refused("guest", id, HttpStatusCode.Unauthorized, "signed_out");
        await Refused("other account", id, HttpStatusCode.Forbidden, "not_registered");
        await Refused("staff", id, HttpStatusCode.Forbidden, "not_registered");
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Api.GetAsync($"/api/v2/{collection}/{id}")).StatusCode);

        using var created = await Post("member", id);
        Assert.Equal(id, (await created.Json(HttpStatusCode.Created)).GetProperty("id").GetGuid());
        Assert.Equal($"/api/v2/{collection}/{id}", created.Headers.Location?.ToString());
        Assert.Equal(HttpStatusCode.Conflict, (await Post("member", id)).StatusCode); // Checkme.API's own answer

        // Registered as the other kind, ended before it was made, and no id at all.
        var otherKind = Guid.NewGuid();
        await fixture.Register(otherKind, collection == "lists" ? "stores" : "lists", "members");
        await Refused("owner", otherKind, HttpStatusCode.Forbidden, "not_registered");
        var ended = Guid.NewGuid();
        await fixture.Register(ended, collection, "members");
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Callers["owner"].DeleteAsync($"{fixture.Party}/documents/{ended}")).StatusCode);
        await Refused("owner", ended, HttpStatusCode.Forbidden, "not_registered");
        await Refused("owner", null, HttpStatusCode.Forbidden, "not_registered");
        await (await fixture.Callers["owner"].PostAsync($"/api/v2/{collection}", null)).IsProblem(HttpStatusCode.Forbidden, "not_registered");

        Task<HttpResponseMessage> Post(string caller, Guid? newId) =>
            fixture.Callers[caller].PostAsJsonAsync($"/api/v2/{collection}", new { id = newId, name = "Shop" });

        async Task Refused(string caller, Guid? newId, HttpStatusCode status, string code) =>
            await (await Post(caller, newId)).IsProblem(status, code);
    }

    [Fact]
    public async Task A_creating_call_that_cannot_be_read_or_is_too_large_is_refused_by_the_gateway()
    {
        var anna = fixture.Callers["owner"];
        foreach (var body in new[] { "{", "[]", """{"id":"abc"}""", """{"id":5}""" })
        {
            await (await anna.PostAsync("/api/v2/lists", new StringContent(body, Encoding.UTF8, "application/json"))).IsProblem(HttpStatusCode.BadRequest, "invalid");
        }

        await (await anna.PostAsync("/api/v2/lists", new StringContent("{}"))).IsProblem(HttpStatusCode.BadRequest, "invalid");

        var large = new { id = Guid.NewGuid(), name = new string('x', 17 * 1024) };
        await (await anna.PostAsJsonAsync("/api/v2/stores", large)).IsProblem(HttpStatusCode.RequestEntityTooLarge, "too_large");
        using var chunked = new HttpRequestMessage(HttpMethod.Post, "/api/v2/stores") { Content = JsonContent.Create(large) };
        chunked.Headers.TransferEncodingChunked = true;
        await (await anna.SendAsync(chunked)).IsProblem(HttpStatusCode.RequestEntityTooLarge, "too_large");
    }

    [Fact]
    public async Task What_was_checked_is_what_is_forwarded()
    {
        // An API that answers with what it was asked.
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var echo = builder.Build();
        echo.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            await context.Response.WriteAsync($"{context.Request.Path}{context.Request.QueryString} {await reader.ReadToEndAsync()}");
        });
        await echo.StartAsync();
        var address = echo.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var host = new AccountsHost(("ReverseProxy:Clusters:checkme:Destinations:local:Address", address));
        host.UseKestrel();
        var anna = await host.SignedIn("Anna");
        var party = await CreateParty(anna);
        var (mine, foreign) = (Guid.NewGuid(), Guid.NewGuid());
        await (await Put(anna, party, mine, new { kind = "store", name = "A", access = "members" })).Json(HttpStatusCode.Created);

        Assert.Equal($"/api/v2/stores/{mine}/ops?a=1 ", await anna.GetStringAsync($"/API/V2/Stores/{mine:N}/ops/?a=1"));

        // Named twice: the gateway takes one of them, and Checkme.API must not see the other.
        await (await Create($$"""{"id":"{{mine}}","ID":"{{foreign}}","name":"B"}""", false)).IsProblem(HttpStatusCode.Forbidden, "not_registered");
        foreach (var chunked in new[] { false, true })
        {
            using var created = await Create($$"""{"id":"{{foreign}}","ID":"{{mine}}","name":"Магазин","more":1}""", chunked);
            var forwarded = (await created.Content.ReadAsStringAsync()).Split(' ', 2);
            Assert.Equal("/api/v2/stores", forwarded[0]);
            var body = JsonSerializer.Deserialize<Dictionary<string, string>>(forwarded[1])!;
            Assert.Equal(new() { ["id"] = mine.ToString(), ["name"] = "Магазин" }, body);
        }

        async Task<HttpResponseMessage> Create(string body, bool chunked)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v2/stores/") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.TransferEncodingChunked = chunked;
            return await anna.SendAsync(request);
        }
    }

    // ---- Ways around

    [Theory]
    [InlineData("/api/v2/lists/{D}")]
    [InlineData("/API/v2/LISTS/{D}/")]
    [InlineData("/api/v2/lists/{N}")]
    [InlineData("/api/v2/lists/%7B{D}%7D")]
    [InlineData("/api/v2/lists/%20{D}")]
    [InlineData("/api/v2/%6Cists/{D}")]
    [InlineData("/api/v2/lists/./{D}")]
    [InlineData("/api/v2/lists/{link}/../{D}")]
    [InlineData("/api/v2/lists/{link}/%2e%2e/{D}")]
    [InlineData("/openapi/../api/v2/lists/{D}")]
    [InlineData("/openapi/%2e%2e/api/v2/lists/{D}")]
    public async Task No_spelling_of_the_path_leads_past_the_check(string spelling)
    {
        // Each does name the list: a member gets it.
        using var opened = await Raw(fixture.Callers["member"], spelling);
        Assert.Contains("Milk", await opened.Content.ReadAsStringAsync());

        await (await Raw(fixture.Callers["guest"], spelling)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        await (await Raw(fixture.Callers["other account"], spelling)).IsProblem(HttpStatusCode.NotFound, "not_found");
    }

    [Theory]
    [InlineData("/api/v2//lists/{D}")]
    [InlineData("//api/v2/lists/{D}")]
    [InlineData("/api//v2/lists/{D}")]
    [InlineData("/api/v2/lists//{D}")]
    [InlineData("/api/v2/lists/{D}//")]
    [InlineData("/api/v2/lists%2F{D}")]
    [InlineData("/api/v2%2Flists/{D}")]
    [InlineData("/api/v2/lists/{link}%2F..%2F{D}")]
    [InlineData("/api/v2/lists/{link}/..%2F{D}")]
    [InlineData("/api/v2/lists/{link}/..%5C{D}")]
    [InlineData("/api/v2/lists/{link}/%252e%252e/{D}")]
    [InlineData("/api/v2/lists/{link}/..;/{D}")]
    [InlineData("/openapi/..%2Fapi/v2/lists/{D}")]
    [InlineData("/openapi/..%5Capi/v2/lists/{D}")]
    [InlineData("/openapi/%252e%252e/api/v2/lists/{D}")]
    [InlineData("/health/../api/v2/items/{D}")]
    public async Task A_path_of_another_shape_opens_nothing_for_anyone(string spelling)
    {
        foreach (var caller in fixture.Callers.Values)
        {
            using var response = await Raw(caller, spelling);
            Assert.DoesNotContain("Milk", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task An_id_registered_as_a_list_is_no_store()
    {
        var id = fixture.Documents["lists link"];
        await (await fixture.Api.PostAsJsonAsync("/api/v2/stores", new { id, name = "Same id" })).Json(HttpStatusCode.Created);

        await (await fixture.Callers["member"].GetAsync($"/api/v2/stores/{id}")).IsProblem(HttpStatusCode.NotFound, "not_found");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://evil.example")]
    public async Task Another_site_cannot_use_the_session(string? origin)
    {
        using var signIn = await AccountsHost.SignIn(fixture.Host.Browser(), "Anna"); // the same account
        var foreign = fixture.Host.Browser(origin);
        foreign.DefaultRequestHeaders.Add("Cookie", $"gateway-session={signIn.Token()}");
        var members = fixture.Documents["lists members"];
        var before = await fixture.Version("lists", members);

        await (await foreign.PostAsync($"/api/v2/lists/{members}/ops", ForwardingFixture.Ops("lists"))).IsProblem(HttpStatusCode.Forbidden, "bad_origin");
        var id = Guid.NewGuid();
        await fixture.Register(id, "lists", "members");
        await (await foreign.PostAsJsonAsync("/api/v2/lists", new { id })).IsProblem(HttpStatusCode.Forbidden, "bad_origin");
        Assert.Equal(before, await fixture.Version("lists", members));
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Api.GetAsync($"/api/v2/lists/{id}")).StatusCode);

        // Reading changes nothing, and a list shared by link needs no session, so none is used.
        Assert.Equal(HttpStatusCode.OK, (await foreign.GetAsync($"/api/v2/lists/{members}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await foreign.PostAsync($"/api/v2/lists/{fixture.Documents["lists link"]}/ops", ForwardingFixture.Ops("lists"))).StatusCode);
    }

    // ---- Changes work at once

    [Fact]
    public async Task Switching_the_link_off_ending_and_leaving_work_from_the_next_call_on()
    {
        var guest = fixture.Callers["guest"];
        var vera = await fixture.Host.SignedIn("Vera");
        await Join(fixture.Callers["owner"], vera, fixture.Party);
        var id = await fixture.Create("lists", "unregistered");
        var path = $"/api/v2/lists/{id}";
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(path)).StatusCode);

        // A list from before accounts, taken into the household.
        await fixture.Register(id, "lists", "members");
        await (await guest.GetAsync(path)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
        Assert.Equal(HttpStatusCode.OK, (await vera.GetAsync(path)).StatusCode);
        await fixture.Register(id, "lists", "link");
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(path)).StatusCode);
        await fixture.Register(id, "lists", "members");
        await (await guest.GetAsync(path)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");

        var me = (await (await vera.GetAsync("/accounts/v1/me")).Json(HttpStatusCode.OK)).GetProperty("id");
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Callers["owner"].DeleteAsync($"{fixture.Party}/members/{me}")).StatusCode);
        await (await vera.GetAsync(path)).IsProblem(HttpStatusCode.NotFound, "not_found");
        Assert.Equal(HttpStatusCode.NoContent, (await vera.PostAsync("/accounts/v1/signout", null)).StatusCode);
        await (await vera.GetAsync(path)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");

        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Callers["member"].DeleteAsync($"{fixture.Party}/documents/{id}")).StatusCode);
        await (await fixture.Callers["member"].GetAsync(path)).IsProblem(HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task A_member_made_staff_loses_the_lists_and_one_made_a_member_gets_them_from_the_next_call_on()
    {
        var owner = fixture.Callers["owner"];
        var tina = await fixture.Host.SignedIn("Tina");
        await Join(owner, tina, fixture.Party);
        var me = (await (await tina.GetAsync("/accounts/v1/me")).Json(HttpStatusCode.OK)).GetProperty("id");
        var path = $"/api/v2/lists/{fixture.Documents["lists members"]}";
        Assert.Equal(HttpStatusCode.OK, (await tina.GetAsync(path)).StatusCode);

        await (await owner.PatchAsJsonAsync($"{fixture.Party}/members/{me}", new { role = "staff" })).Json(HttpStatusCode.OK);
        await (await tina.GetAsync(path)).IsProblem(HttpStatusCode.NotFound, "not_found");
        await (await owner.PatchAsJsonAsync($"{fixture.Party}/members/{me}", new { role = "member" })).Json(HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.OK, (await tina.GetAsync(path)).StatusCode);
    }

    /// <summary>GET with the path exactly as written; <c>{D}</c> and <c>{N}</c> are the members' list, <c>{link}</c> the open one.</summary>
    private Task<HttpResponseMessage> Raw(HttpClient caller, string spelling)
    {
        var id = fixture.Documents["lists members"];
        var path = spelling.Replace("{D}", $"{id:D}").Replace("{N}", $"{id:N}").Replace("{link}", $"{fixture.Documents["lists link"]}");
        var uri = new Uri(caller.BaseAddress!.GetLeftPart(UriPartial.Authority) + path, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
        return caller.GetAsync(uri);
    }
}
