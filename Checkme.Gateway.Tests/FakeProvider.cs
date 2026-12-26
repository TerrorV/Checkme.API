using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Checkme.Gateway.Tests;

/// <summary>
/// An OpenID Connect provider on a socket of its own, as strict as a real one: a code works once, for the client, the
/// redirect address and the PKCE verifier it was given for. It also plays Facebook, whose addresses are fixed: the
/// gateway's calls to them are led here by <see cref="Backchannel"/>.
/// </summary>
public sealed class FakeProvider : IAsyncDisposable
{
    public const string ClientId = "the-app";
    public const string ClientSecret = "secret-of-the-test";

    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "key-1" };
    private readonly ConcurrentDictionary<string, Dictionary<string, string>> _codes = new();
    private WebApplication _app = null!;

    /// <summary>The address of its socket.</summary>
    public string Address { get; private set; } = "";

    /// <summary>The address it says it has: that of its socket, unless the test reaches it through <see cref="Backchannel"/>.</summary>
    public string Issuer { get; set; } = "";

    /// <summary>Who signs in at the provider.</summary>
    public string Subject { get; set; } = "subject-1";

    public string? Name { get; set; } = "Zlatomira Petrova";

    /// <summary>False: the ID token has no name and it has to be read from user info, as with Okta.</summary>
    public bool NameInIdToken { get; set; } = true;

    /// <summary>What the provider answers instead of a code, e.g. <c>access_denied</c> when the person cancels.</summary>
    public string? Error { get; set; }

    /// <summary>Puts this nonce into the ID token instead of the one it was asked for.</summary>
    public string? WrongNonce { get; set; }

    public string? WrongAudience { get; set; }

    /// <summary>Signs the ID token with a key that is not the published one.</summary>
    public bool WrongKey { get; set; }

    /// <summary>The query of the last request to sign someone in.</summary>
    public Dictionary<string, string> LastAuthorization { get; private set; } = [];

    /// <summary>Everything the gateway was given and must not log: codes, tokens, states and nonces.</summary>
    public ConcurrentBag<string> Secrets { get; } = [];

    public ConcurrentBag<string> Calls { get; } = [];

    public static async Task<FakeProvider> Start()
    {
        var provider = new FakeProvider();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = provider._app = builder.Build();
        app.Use((HttpContext context, RequestDelegate next) =>
        {
            provider.Calls.Add(context.Request.Path);
            return next(context);
        });
        app.MapGet("/.well-known/openid-configuration", provider.Discovery);
        app.MapGet("/keys", provider.Keys);
        app.MapGet("/authorize", provider.Authorize);
        app.MapPost("/token", provider.Token);
        app.MapGet("/userinfo", provider.UserInfo);
        // Facebook, whose addresses carry the version of its API.
        app.MapGet("/{version}/dialog/oauth", provider.Authorize);
        app.MapPost("/{version}/oauth/access_token", provider.Token);
        app.MapGet("/{version}/me", provider.FacebookMe);
        await app.StartAsync();
        provider.Issuer = provider.Address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return provider;
    }

    /// <summary>Leads the gateway's own calls here, whatever host they name.</summary>
    public HttpMessageHandler Backchannel() => new Redirecting(new Uri(Address)) { InnerHandler = new SocketsHttpHandler() };

    /// <summary>What a browser does at the provider: opens the address and returns the one it is sent back to.</summary>
    /// <param name="at">Stands in for the host in the address, which is the real Facebook's.</param>
    public static async Task<string> Follow(Uri address, FakeProvider? at = null)
    {
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false });
        using var response = await client.GetAsync(at is null ? address : new Uri(new Uri(at.Address), address.PathAndQuery));
        return response.Headers.Location!.OriginalString;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private IResult Discovery() => Results.Json(new
    {
        issuer = Issuer,
        authorization_endpoint = $"{Issuer}/authorize",
        token_endpoint = $"{Issuer}/token",
        userinfo_endpoint = $"{Issuer}/userinfo",
        jwks_uri = $"{Issuer}/keys",
    });

    private IResult Keys()
    {
        var key = _key.Rsa.ExportParameters(includePrivateParameters: false);
        return Results.Json(new
        {
            keys = new[]
            {
                new { kty = "RSA", use = "sig", alg = "RS256", kid = _key.KeyId, n = WebEncoders.Base64UrlEncode(key.Modulus!), e = WebEncoders.Base64UrlEncode(key.Exponent!) },
            },
        });
    }

    private IResult Authorize(HttpContext context)
    {
        var request = LastAuthorization = context.Request.Query.ToDictionary(p => p.Key, p => p.Value.ToString());
        Secrets.Add(request["state"]);
        var answer = new Dictionary<string, string?> { ["state"] = request["state"] };
        if (Error is not null)
        {
            answer["error"] = Error;
            answer["error_description"] = $"{Name} did not agree";
        }
        else
        {
            answer["code"] = NewSecret();
            _codes[answer["code"]!] = request;
        }

        return Results.Redirect(QueryHelpers.AddQueryString(request["redirect_uri"], answer));
    }

    // With the context as its only parameter it would be taken for a RequestDelegate, whose result is dropped.
    private async Task<IResult> Token(HttpContext context, CancellationToken cancellationToken)
    {
        var form = await context.Request.ReadFormAsync(cancellationToken);
        if (form["client_id"] != ClientId || form["client_secret"] != ClientSecret)
        {
            return Results.Json(new { error = "invalid_client", error_description = $"{Name} cannot sign in" }, statusCode: 401);
        }

        if (!_codes.TryRemove(form["code"].ToString(), out var request)
            || form["redirect_uri"] != request["redirect_uri"]
            || request["client_id"] != ClientId
            || request["code_challenge_method"] != "S256"
            || request["code_challenge"] != WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))))
        {
            return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
        }

        var accessToken = NewSecret();
        return request.TryGetValue("nonce", out var nonce)
            ? Results.Json(new { access_token = accessToken, token_type = "Bearer", expires_in = 300, id_token = IdToken(nonce) })
            : Results.Json(new { access_token = accessToken, token_type = "bearer", expires_in = 300 });
    }

    private string IdToken(string nonce)
    {
        Secrets.Add(nonce);
        var claims = new Dictionary<string, object> { ["sub"] = Subject, ["nonce"] = WrongNonce ?? nonce };
        if (NameInIdToken && Name is not null)
        {
            claims["name"] = Name;
        }

        var key = WrongKey ? new RsaSecurityKey(RSA.Create(2048)) { KeyId = _key.KeyId } : _key;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = WrongAudience ?? ClientId,
            Claims = claims,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
        });
        Secrets.Add(token);
        return token;
    }

    private IResult UserInfo(HttpContext context) =>
        Secrets.Contains(context.Request.Headers.Authorization.ToString().Replace("Bearer ", ""))
            ? Results.Json(new { sub = Subject, name = Name, email = "zlatomira@mail.example" })
            : Results.Unauthorized();

    /// <summary>Facebook gives what is asked for in <c>fields</c> only.</summary>
    private IResult FacebookMe(string fields, string access_token)
    {
        var all = new Dictionary<string, string?> { ["id"] = Subject, ["name"] = Name, ["email"] = "zlatomira@mail.example" };
        return Secrets.Contains(access_token)
            ? Results.Json(fields.Split(',').ToDictionary(field => field, field => all[field]))
            : Results.Unauthorized();
    }

    private string NewSecret()
    {
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        Secrets.Add(secret);
        return secret;
    }

    private sealed class Redirecting(Uri target) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new Uri(target, request.RequestUri!.PathAndQuery);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
