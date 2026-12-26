using System.Text.Encodings.Web;
using System.Text.Json;
using Checkme.Accounts;
using Microsoft.AspNetCore.Http.Features;

namespace Checkme.Gateway.Accounts;

/// <summary>The endpoints of accounts-v1.md under <c>/accounts/v1</c>, as far as they are built.</summary>
internal static partial class AccountEndpoints
{
    /// <summary>Every body here is a name or two.</summary>
    public const long MaxRequestBodyBytes = 16 * 1024;

    private const string TestProvider = "test";
    private const string InvalidName = "The name must have 1 to 60 characters.";

    public static void MapAccountEndpoints(this IEndpointRouteBuilder app, AccountsSettings settings)
    {
        var open = app.MapGroup("/accounts/v1").AddEndpointFilter(Guard);
        open.MapGet("/providers", () => Results.Ok(settings.TestSignIn
            ? new[] { new ProviderDto(TestProvider, "Test sign-in") }
            : []));
        open.MapGet("/signin/{provider}", SignIn).RequireRateLimiting(AccountsSetup.RateLimitPolicy);
        if (settings.TestSignIn)
        {
            open.MapPost("/signin/" + TestProvider, TestSignIn).RequireRateLimiting(AccountsSetup.RateLimitPolicy);
        }

        open.MapPost("/signout", SignOut);

        var signedIn = open.MapGroup("").AddEndpointFilter(RequireSession);
        signedIn.MapGet("/me", GetMe);
        signedIn.MapPatch("/me", RenameMe);
        signedIn.MapPost("/parties", CreateParty);
        signedIn.MapGet("/parties/{partyId:guid}", GetParty);
        signedIn.MapPatch("/parties/{partyId:guid}", RenameParty);

        // Anything else under /accounts is unknown, never the app shell.
        app.MapFallback("/accounts/{**rest}", AccountProblems.NotFound);
    }

    /// <summary>
    /// For every call: answers are not cached and bodies are small. For every changing call: it must come from the
    /// app's own pages (rule 2). Sign-in is included, so that no other site can sign a visitor in as someone else.
    /// </summary>
    private static async ValueTask<object?> Guard(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        context.Response.Headers.CacheControl = "no-store";

        if (!HttpMethods.IsGet(context.Request.Method))
        {
            var settings = context.RequestServices.GetRequiredService<AccountsSettings>();
            if (context.Request.Headers.Origin is not [{ } origin] || origin != settings.PublicOrigin)
            {
                return AccountProblems.BadOrigin();
            }

            if (context.Request.ContentLength > MaxRequestBodyBytes)
            {
                return AccountProblems.TooLarge();
            }

            // A body without a declared length is cut off by the server.
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = MaxRequestBodyBytes;
            }
        }

        return await next(invocation);
    }

    private static async ValueTask<object?> RequireSession(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next) =>
        invocation.HttpContext.Features.Get<Session>() is null ? AccountProblems.SignedOut() : await next(invocation);

    /// <summary>Sends the browser to the provider. The test provider is a page of the gateway asking for a name.</summary>
    private static IResult SignIn(string provider, string? returnUrl, HttpResponse response, AccountsSettings settings)
    {
        if (!settings.TestSignIn || provider != TestProvider)
        {
            return AccountProblems.NotFound();
        }

        // The name is posted, not put into the address, because addresses end up in logs.
        response.Headers.ContentSecurityPolicy = "default-src 'none'; form-action 'self'; frame-ancestors 'none'";
        return Results.Content(
            $"""
            <!doctype html>
            <html lang="en">
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Test sign-in</title>
            <h1>Test sign-in</h1>
            <p>For test hosts only. The same name is the same account.</p>
            <form method="post" action="/accounts/v1/signin/{TestProvider}">
            <input type="hidden" name="returnUrl" value="{HtmlEncoder.Default.Encode(ReturnUrl.Local(returnUrl))}">
            <label>Name <input name="name" required maxlength="{AccountNames.MaxLength}" autofocus></label>
            <button>Sign in</button>
            </form>
            </html>
            """,
            "text/html; charset=utf-8");
    }

    private static async Task<IResult> TestSignIn(
        HttpContext context, SessionStore sessions, SessionCookie cookie, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (!context.Request.HasFormContentType)
        {
            return AccountProblems.Invalid("body", "A form is expected.");
        }

        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(cancellationToken);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return AccountProblems.TooLarge();
        }
        catch (Exception e) when (e is InvalidDataException or BadHttpRequestException)
        {
            return AccountProblems.Invalid("body", "The form cannot be read.");
        }

        if (AccountNames.Normalize(form["name"]) is not { } name)
        {
            return AccountProblems.Invalid("name", InvalidName);
        }

        var session = await sessions.BeginAsync(TestProvider, name, name, cancellationToken);
        if (context.Features.Get<Session>() is { } previous)
        {
            // This browser's cookie is replaced, so nobody could end the old session any more.
            await sessions.EndAsync(previous, everywhere: false, cancellationToken);
        }

        cookie.Write(context.Response, session.Token);
        LogSignedIn(Logger(loggers), session.AccountId, TestProvider);
        context.Response.Headers.Location = ReturnUrl.Local(form["returnUrl"]);
        return Results.StatusCode(StatusCodes.Status303SeeOther);
    }

    private static async Task<IResult> SignOut(
        HttpContext context, SessionStore sessions, SessionCookie cookie, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var everywhere = false;
        if (context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
        {
            var (body, problem) = await ReadBody<SignOutRequest>(context.Request, cancellationToken);
            if (body is null)
            {
                return problem!;
            }

            everywhere = body.Everywhere ?? false;
        }

        if (context.Features.Get<Session>() is { } session)
        {
            await sessions.EndAsync(session, everywhere, cancellationToken);
            LogSignedOut(Logger(loggers), session.AccountId, everywhere);
        }

        cookie.Delete(context.Response);
        return Results.NoContent();
    }

    private static async Task<IResult> GetMe(HttpContext context, PartyStore parties, CancellationToken cancellationToken) =>
        await parties.GetMeAsync(Caller(context), cancellationToken) is { } me ? Results.Ok(me) : AccountProblems.SignedOut();

    private static async Task<IResult> RenameMe(HttpContext context, PartyStore parties, CancellationToken cancellationToken)
    {
        var (body, problem) = await ReadBody<RenameMeRequest>(context.Request, cancellationToken);
        if (body is null)
        {
            return problem!;
        }

        if (AccountNames.Normalize(body.DisplayName) is not { } displayName)
        {
            return AccountProblems.Invalid("displayName", InvalidName);
        }

        await parties.RenameMeAsync(Caller(context), displayName, cancellationToken);
        return await GetMe(context, parties, cancellationToken);
    }

    private static async Task<IResult> CreateParty(HttpContext context, PartyStore parties, CancellationToken cancellationToken)
    {
        var (body, problem) = await ReadBody<CreatePartyRequest>(context.Request, cancellationToken);
        if (body is null)
        {
            return problem!;
        }

        if (body.Id == Guid.Empty)
        {
            return AccountProblems.Invalid("id", "id must not be the empty GUID.");
        }

        if (AccountNames.Normalize(body.Name) is not { } name)
        {
            return AccountProblems.Invalid("name", InvalidName);
        }

        var partyId = body.Id ?? Guid.NewGuid();
        var status = await parties.CreateAsync(Caller(context), partyId, name, cancellationToken);
        if (status == CreatePartyStatus.IdTaken)
        {
            return AccountProblems.PartyExists();
        }

        var party = await parties.GetAsync(Caller(context), partyId, cancellationToken);
        return party is null ? AccountProblems.NotFound()
            : status == CreatePartyStatus.Created ? Results.Created($"/accounts/v1/parties/{partyId}", party)
            : Results.Ok(party);
    }

    private static async Task<IResult> GetParty(
        Guid partyId, HttpContext context, PartyStore parties, CancellationToken cancellationToken) =>
        await parties.GetAsync(Caller(context), partyId, cancellationToken) is { } party
            ? Results.Ok(party)
            : AccountProblems.NotFound();

    private static async Task<IResult> RenameParty(
        Guid partyId, HttpContext context, PartyStore parties, CancellationToken cancellationToken)
    {
        var (body, problem) = await ReadBody<RenamePartyRequest>(context.Request, cancellationToken);
        if (body is null)
        {
            return problem!;
        }

        if (AccountNames.Normalize(body.Name) is not { } name)
        {
            return AccountProblems.Invalid("name", InvalidName);
        }

        return await parties.RenameAsync(Caller(context), partyId, name, cancellationToken) switch
        {
            PartyAccess.Allowed => await GetParty(partyId, context, parties, cancellationToken),
            PartyAccess.OwnerOnly => AccountProblems.OwnerOnly(),
            _ => AccountProblems.NotFound(),
        };
    }

    private static Guid Caller(HttpContext context) => context.Features.GetRequiredFeature<Session>().AccountId;

    /// <summary>Read by hand, because the framework's own binding answers a bad body without a <c>code</c>.</summary>
    private static async Task<(T? Body, IResult? Problem)> ReadBody<T>(HttpRequest request, CancellationToken cancellationToken)
        where T : class
    {
        if (!request.HasJsonContentType())
        {
            return (null, AccountProblems.Invalid("body", "A JSON body is expected."));
        }

        try
        {
            var body = await JsonSerializer.DeserializeAsync<T>(request.Body, JsonSerializerOptions.Web, cancellationToken);
            return body is null ? (null, AccountProblems.Invalid("body", "A JSON object is expected.")) : (body, null);
        }
        catch (JsonException)
        {
            return (null, AccountProblems.Invalid("body", "The JSON cannot be read or has a value of the wrong type."));
        }
        catch (BadHttpRequestException e)
        {
            return (null, e.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? AccountProblems.TooLarge()
                : AccountProblems.Invalid("body", "The body cannot be read."));
        }
    }

    private static ILogger Logger(ILoggerFactory loggers) => loggers.CreateLogger(typeof(AccountEndpoints).Namespace!);

    // Rule 6: IDs only, never names, tokens or cookies.
    [LoggerMessage(EventId = 10, Level = LogLevel.Information, Message = "Account {AccountId} signed in with {Provider}")]
    private static partial void LogSignedIn(ILogger logger, Guid accountId, string provider);

    [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "Account {AccountId} signed out (everywhere: {Everywhere})")]
    private static partial void LogSignedOut(ILogger logger, Guid accountId, bool everywhere);

    private sealed record ProviderDto(string Name, string DisplayName);

    private sealed record SignOutRequest(bool? Everywhere);

    private sealed record RenameMeRequest(string? DisplayName);

    private sealed record CreatePartyRequest(Guid? Id, string? Name);

    private sealed record RenamePartyRequest(string? Name);
}
