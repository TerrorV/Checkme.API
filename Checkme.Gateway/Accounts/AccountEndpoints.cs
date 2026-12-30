using System.Text.Encodings.Web;
using System.Text.Json;
using Checkme.Accounts;
using Checkme.Gateway.Accounts.Exports;
using Microsoft.AspNetCore.Http.Features;

namespace Checkme.Gateway.Accounts;

/// <summary>The endpoints of accounts-v1.md under <c>/accounts/v1</c>.</summary>
internal static partial class AccountEndpoints
{
    /// <summary>Every body here is a name or two.</summary>
    public const long MaxRequestBodyBytes = 16 * 1024;

    private const string TestProvider = "test";
    private const string InvalidKind = "The kind must be \"household\" or \"business\".";
    private const string AllowedInNames = "Line breaks and characters that turn the direction of writing are not allowed.";
    private const string InvalidName = "The name must have 1 to 60 characters. " + AllowedInNames;

    public static void MapAccountEndpoints(this IEndpointRouteBuilder app, AccountsSettings settings)
    {
        var open = app.MapGroup("/accounts/v1").AddEndpointFilter(Guard);
        open.MapGet("/providers", () => Results.Ok(settings.TestSignIn
            ? new[] { new ProviderDto(TestProvider, "Test sign-in") }
            : settings.Providers.Select(provider => new ProviderDto(provider.Name, provider.DisplayName))));
        open.MapGet("/signin/{provider}", SignIn).RequireRateLimiting(AccountsSetup.RateLimitPolicy);
        // A configured provider's own handler answers before this endpoint is reached (ProviderSignIn). It is here so
        // that these calls are counted too (rule 5), and for the providers that do not exist.
        open.MapGet("/signin/{provider}/callback", AccountProblems.NotFound).RequireRateLimiting(AccountsSetup.RateLimitPolicy);
        if (settings.TestSignIn)
        {
            open.MapPost("/signin/" + TestProvider, TestSignIn).RequireRateLimiting(AccountsSetup.RateLimitPolicy);
        }

        open.MapPost("/signout", SignOut);

        var signedIn = open.MapGroup("").AddEndpointFilter(RequireSession);
        signedIn.MapGet("/me", GetMe);
        signedIn.MapPatch("/me", RenameMe);
        signedIn.MapDelete("/me", DeleteMe);
        signedIn.MapGet("/me/record", GetMyRecord);
        signedIn.MapPost("/parties", CreateParty);
        signedIn.MapGet("/parties/{partyId:guid}", GetParty);
        signedIn.MapPatch("/parties/{partyId:guid}", ChangeParty);
        signedIn.MapDelete("/parties/{partyId:guid}", DeleteParty);
        signedIn.MapPatch("/parties/{partyId:guid}/members/{memberId:guid}", SetMemberRole);
        signedIn.MapDelete("/parties/{partyId:guid}/members/{memberId:guid}", RemoveMember);
        signedIn.MapGet("/parties/{partyId:guid}/documents", ListDocuments);
        signedIn.MapPut("/parties/{partyId:guid}/documents/{documentId:guid}", RegisterDocument);
        signedIn.MapDelete("/parties/{partyId:guid}/documents/{documentId:guid}", EndDocument);
        signedIn.MapGet("/parties/{partyId:guid}/export/size", GetExportSize);
        signedIn.MapPost("/parties/{partyId:guid}/export", StartExport);
        signedIn.MapGet("/parties/{partyId:guid}/export", GetExport);
        signedIn.MapGet("/parties/{partyId:guid}/export/file", DownloadExport);
        signedIn.MapDelete("/parties/{partyId:guid}/export", DeleteExport);

        var invitations = signedIn.MapGroup("").RequireRateLimiting(AccountsSetup.RateLimitPolicy);
        invitations.MapPost("/parties/{partyId:guid}/invitations", CreateInvitation);
        invitations.MapGet("/parties/{partyId:guid}/invitations", ListInvitations);
        invitations.MapDelete("/parties/{partyId:guid}/invitations/{invitationId:guid}", WithdrawInvitation);
        invitations.MapPost("/invitations/look", LookAtInvitation);
        invitations.MapPost("/invitations/accept", AcceptInvitation);

        // Anything else under /accounts and /parties is unknown, never the app shell.
        app.MapFallback("/accounts/{**rest}", AccountProblems.NotFound);
        app.MapFallback("/parties/{**rest}", AccountProblems.NotFound);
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
            if (!IsFromApp(context))
            {
                return AccountProblems.BadOrigin();
            }

            if (LimitBody(context) is { } tooLarge)
            {
                return tooLarge;
            }
        }

        return await next(invocation);
    }

    /// <summary>Rule 2: does the browser say that the call comes from the app's own pages?</summary>
    internal static bool IsFromApp(HttpContext context) =>
        context.Request.Headers.Origin is [{ } origin]
        && origin == context.RequestServices.GetRequiredService<AccountsSettings>().PublicOrigin;

    /// <summary>Refuses a body over <see cref="MaxRequestBodyBytes"/>; one without a declared length is cut off by the server.</summary>
    internal static IResult? LimitBody(HttpContext context)
    {
        if (context.Request.ContentLength > MaxRequestBodyBytes)
        {
            return AccountProblems.TooLarge();
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxRequestBodyBytes;
        }

        return null;
    }

    private static async ValueTask<object?> RequireSession(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next) =>
        invocation.HttpContext.Features.Get<Session>() is null ? AccountProblems.SignedOut() : await next(invocation);

    /// <summary>Sends the browser to the provider. The test provider is a page of the gateway asking for a name.</summary>
    private static async Task<IResult> SignIn(string provider, string? returnUrl, HttpContext context, AccountsSettings settings)
    {
        if (settings.Providers.Any(configured => configured.Name == provider))
        {
            await ProviderSignIn.SendToProviderAsync(context, provider, returnUrl);
            return Results.Empty;
        }

        if (!settings.TestSignIn || provider != TestProvider)
        {
            return AccountProblems.NotFound();
        }

        // The name is posted, not put into the address, because addresses end up in logs.
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; form-action 'self'; frame-ancestors 'none'";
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

    private static async Task<IResult> TestSignIn(HttpContext context, CancellationToken cancellationToken)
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

        if (await BeginSession(context, TestProvider, issuer: TestProvider, subject: name, firstDisplayName: name) is { } wait)
        {
            AccountProblems.SetRetryAfter(context, wait);
            return AccountProblems.RateLimited();
        }

        context.Response.Headers.Location = ReturnUrl.Local(form["returnUrl"]);
        return Results.StatusCode(StatusCodes.Status303SeeOther);
    }

    /// <summary>
    /// Signs this browser in as the person whom <paramref name="issuer"/> knows as <paramref name="subject"/>. Not null: it
    /// was refused, because too many came from this address within an hour, and this is how long to wait.
    /// </summary>
    internal static async Task<TimeSpan?> BeginSession(
        HttpContext context, string provider, string issuer, string subject, string firstDisplayName)
    {
        var services = context.RequestServices;
        var sessions = services.GetRequiredService<SessionStore>();
        var limits = services.GetRequiredService<SignInLimits>();
        var address = ClientAddress.Of(context);
        var wait = limits.SignIn(address);
        if (wait is null && !await sessions.HasAccountAsync(issuer, subject, context.RequestAborted))
        {
            wait = limits.NewAccount(address);
        }

        if (wait is not null)
        {
            LogTooManySignIns(Logger(services.GetRequiredService<ILoggerFactory>()), provider);
            return wait;
        }

        var session = await sessions.BeginAsync(issuer, subject, firstDisplayName, context.RequestAborted);
        if (context.Features.Get<Session>() is { } previous)
        {
            // This browser's cookie is replaced, so nobody could end the old session any more.
            await sessions.EndAsync(previous, everywhere: false, context.RequestAborted);
        }

        services.GetRequiredService<SessionCookie>().Write(context.Response, session.Token);
        LogSignedIn(Logger(services.GetRequiredService<ILoggerFactory>()), session.AccountId, provider);
        return null;
    }

    private static async Task<IResult> SignOut(
        HttpContext context, SessionStore sessions, SessionCookie cookie, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var everywhere = false;
        if (HasBody(context))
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

    private static async Task<IResult> DeleteMe(
        HttpContext context, PartyStore parties, InventorySync inventory, ContentsSync contents, TraceRemover traces, PartyExporter exporter, SessionCookie cookie, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (await parties.DeleteAccountAsync(Caller(context), cancellationToken) is not { } deletedParties)
        {
            return AccountProblems.LastOwner();
        }

        foreach (var partyId in deletedParties)
        {
            exporter.Stop(partyId);
            inventory.Update(partyId);
            contents.Update(partyId);
            LogPartyDeleted(Logger(loggers), Caller(context), partyId);
        }

        traces.Wake();
        LogAccountDeleted(Logger(loggers), Caller(context));
        cookie.Delete(context.Response);
        return Results.NoContent();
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

        if (!TryReadKind(body.Kind, out var kind))
        {
            return AccountProblems.Invalid("kind", InvalidKind);
        }

        var partyId = body.Id ?? Guid.NewGuid();
        var (status, retryAfter) = await parties.CreateAsync(Caller(context), partyId, name, kind ?? PartyKind.Household, cancellationToken);
        switch (status)
        {
            case CreatePartyStatus.IdTaken:
                return AccountProblems.PartyExists();
            case CreatePartyStatus.TooMany:
                return AccountProblems.TooManyParties("You own as many households and businesses as one person can.");
            case CreatePartyStatus.TooManyToday:
                AccountProblems.SetRetryAfter(context, retryAfter);
                return AccountProblems.TooManyNewParties();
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

    private static async Task<IResult> ChangeParty(
        Guid partyId, HttpContext context, PartyStore parties, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var (body, problem) = await ReadBody<ChangePartyRequest>(context.Request, cancellationToken);
        if (body is null)
        {
            return problem!;
        }

        if (!TryReadKind(body.Kind, out var kind))
        {
            return AccountProblems.Invalid("kind", InvalidKind);
        }

        var name = AccountNames.Normalize(body.Name);
        if (name is null && (body.Name is not null || kind is null))
        {
            return AccountProblems.Invalid("name", InvalidName);
        }

        var access = await parties.ChangeAsync(Caller(context), partyId, name, kind, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return Refused(access);
        }

        if (kind is not null)
        {
            LogKindSet(Logger(loggers), Caller(context), partyId, kind.Value);
        }

        return await GetParty(partyId, context, parties, cancellationToken);
    }

    /// <summary>Read as text: the enum's own converter would also take numbers. False for an unknown word; no word is null.</summary>
    private static bool TryReadKind(string? text, out PartyKind? kind)
    {
        kind = text switch { "household" => PartyKind.Household, "business" => PartyKind.Business, _ => null };
        return text is null || kind is not null;
    }

    private static async Task<IResult> DeleteParty(
        Guid partyId, HttpContext context, PartyStore parties, InventorySync inventory, ContentsSync contents, TraceRemover traces, PartyExporter exporter, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var access = await parties.DeleteAsync(Caller(context), partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return Refused(access);
        }

        exporter.Stop(partyId);
        inventory.Update(partyId);
        contents.Update(partyId);
        traces.Wake();
        LogPartyDeleted(Logger(loggers), Caller(context), partyId);
        return Results.NoContent();
    }

    private static async Task<IResult> SetMemberRole(
        Guid partyId, Guid memberId, HttpContext context, PartyStore parties, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var (body, problem) = await ReadBody<SetRoleRequest>(context.Request, cancellationToken);
        if (body is null)
        {
            return problem!;
        }

        if (RoleNames.Parse(body.Role) is not { } role)
        {
            return AccountProblems.Invalid("role", "The role must be \"owner\", \"member\" or \"staff\".");
        }

        var change = await parties.SetRoleAsync(Caller(context), partyId, memberId, role, cancellationToken);
        if (change != MemberChange.Done)
        {
            return Refused(change);
        }

        LogRoleSet(Logger(loggers), Caller(context), memberId, role, partyId);
        return await GetParty(partyId, context, parties, cancellationToken);
    }

    private static async Task<IResult> RemoveMember(
        Guid partyId, Guid memberId, HttpContext context, PartyStore parties, TraceRemover traces, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var change = await parties.RemoveAsync(Caller(context), partyId, memberId, cancellationToken);
        if (change != MemberChange.Done)
        {
            return Refused(change);
        }

        traces.Wake();
        LogMemberRemoved(Logger(loggers), Caller(context), memberId, partyId);
        return Results.NoContent();
    }

    private static async Task<IResult> CreateInvitation(
        Guid partyId, HttpContext context, InvitationStore invitations, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        // Without a body, as before there were roles to choose from, the invitation is for a member.
        var role = PartyRole.Member;
        if (HasBody(context))
        {
            var (body, problem) = await ReadBody<InviteRequest>(context.Request, cancellationToken);
            if (body is null)
            {
                return problem!;
            }

            if (body.Role is not null)
            {
                if (RoleNames.Parse(body.Role) is not { } asked || asked == PartyRole.Owner)
                {
                    return AccountProblems.Invalid("role", "The role must be \"member\" or \"staff\".");
                }

                role = asked;
            }
        }

        var (access, invitation) = await invitations.CreateAsync(Caller(context), partyId, role, cancellationToken);
        if (invitation is null)
        {
            return Refused(access);
        }

        LogInvited(Logger(loggers), Caller(context), invitation.Id, role, partyId);
        return Results.Json(invitation, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ListInvitations(
        Guid partyId, HttpContext context, InvitationStore invitations, CancellationToken cancellationToken)
    {
        var (access, open) = await invitations.ListAsync(Caller(context), partyId, cancellationToken);
        return access == PartyAccess.Allowed ? Results.Ok(open) : Refused(access);
    }

    private static async Task<IResult> WithdrawInvitation(
        Guid partyId, Guid invitationId, HttpContext context, InvitationStore invitations, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var access = await invitations.WithdrawAsync(Caller(context), partyId, invitationId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return Refused(access);
        }

        LogWithdrawn(Logger(loggers), Caller(context), invitationId, partyId);
        return Results.NoContent();
    }

    private static async Task<IResult> LookAtInvitation(
        HttpContext context, InvitationStore invitations, CancellationToken cancellationToken)
    {
        var (token, problem) = await ReadToken(context.Request, cancellationToken);
        if (token is null)
        {
            return problem!;
        }

        return await invitations.LookAsync(token, cancellationToken) is { } preview
            ? Results.Ok(preview)
            : AccountProblems.InvitationInvalid();
    }

    private static async Task<IResult> AcceptInvitation(
        HttpContext context, InvitationStore invitations, PartyStore parties, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var (token, problem) = await ReadToken(context.Request, cancellationToken);
        if (token is null)
        {
            return problem!;
        }

        if (await invitations.AcceptAsync(Caller(context), token, cancellationToken) is not { } accepted)
        {
            return AccountProblems.InvitationInvalid();
        }

        if (accepted.Joined)
        {
            LogJoined(Logger(loggers), Caller(context), accepted.PartyId, accepted.InvitationId);
        }

        return await GetParty(accepted.PartyId, context, parties, cancellationToken);
    }

    private static async Task<(string? Token, IResult? Problem)> ReadToken(HttpRequest request, CancellationToken cancellationToken)
    {
        var (body, problem) = await ReadBody<TokenRequest>(request, cancellationToken);
        return body is null ? (null, problem)
            : body.Token is null ? (null, AccountProblems.Invalid("token", "A token is expected."))
            : (body.Token, null);
    }

    private static IResult Refused(PartyAccess access) => access switch
    {
        PartyAccess.OwnerOnly => AccountProblems.OwnerOnly(),
        PartyAccess.OwnerOrMemberOnly => AccountProblems.OwnerOrMemberOnly(),
        PartyAccess.NotABusiness => AccountProblems.NotABusiness(),
        PartyAccess.HasStaff => AccountProblems.HasStaff(),
        _ => AccountProblems.NotFound(),
    };

    private static IResult Refused(MemberChange change) => change switch
    {
        MemberChange.OwnerOnly => AccountProblems.OwnerOnly(),
        MemberChange.NotABusiness => AccountProblems.NotABusiness(),
        MemberChange.LastOwner => AccountProblems.LastOwner(),
        MemberChange.TooManyParties => AccountProblems.TooManyParties("This person owns as many households and businesses as one person can."),
        _ => AccountProblems.NotFound(),
    };

    private static Guid Caller(HttpContext context) => context.Features.GetRequiredFeature<Session>().AccountId;

    internal static bool HasBody(HttpContext context) =>
        context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true;

    /// <summary>Read by hand, because the framework's own binding answers a bad body without a <c>code</c>.</summary>
    internal static async Task<(T? Body, IResult? Problem)> ReadBody<T>(HttpRequest request, CancellationToken cancellationToken)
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

    [LoggerMessage(EventId = 12, Level = LogLevel.Information, Message = "Account {AccountId} gave account {MemberId} the role {Role} in party {PartyId}")]
    private static partial void LogRoleSet(ILogger logger, Guid accountId, Guid memberId, PartyRole role, Guid partyId);

    [LoggerMessage(EventId = 13, Level = LogLevel.Information, Message = "Account {AccountId} removed account {MemberId} from party {PartyId}")]
    private static partial void LogMemberRemoved(ILogger logger, Guid accountId, Guid memberId, Guid partyId);

    [LoggerMessage(EventId = 14, Level = LogLevel.Information, Message = "Account {AccountId} made invitation {InvitationId} for the role {Role} to party {PartyId}")]
    private static partial void LogInvited(ILogger logger, Guid accountId, Guid invitationId, PartyRole role, Guid partyId);

    [LoggerMessage(EventId = 15, Level = LogLevel.Information, Message = "Account {AccountId} withdrew invitation {InvitationId} to party {PartyId}")]
    private static partial void LogWithdrawn(ILogger logger, Guid accountId, Guid invitationId, Guid partyId);

    [LoggerMessage(EventId = 16, Level = LogLevel.Information, Message = "Account {AccountId} joined party {PartyId} by invitation {InvitationId}")]
    private static partial void LogJoined(ILogger logger, Guid accountId, Guid partyId, Guid invitationId);

    [LoggerMessage(EventId = 19, Level = LogLevel.Information, Message = "Account {AccountId} deleted party {PartyId}")]
    private static partial void LogPartyDeleted(ILogger logger, Guid accountId, Guid partyId);

    [LoggerMessage(EventId = 20, Level = LogLevel.Information, Message = "Account {AccountId} deleted itself")]
    private static partial void LogAccountDeleted(ILogger logger, Guid accountId);

    [LoggerMessage(EventId = 21, Level = LogLevel.Information, Message = "Account {AccountId} made party {PartyId} a {Kind}")]
    private static partial void LogKindSet(ILogger logger, Guid accountId, Guid partyId, PartyKind kind);

    // Without the address, which is not kept.
    [LoggerMessage(EventId = 22, Level = LogLevel.Warning, Message = "A sign-in with {Provider} was refused: too many from its address within an hour")]
    private static partial void LogTooManySignIns(ILogger logger, string provider);

    private sealed record ProviderDto(string Name, string DisplayName);

    private sealed record SignOutRequest(bool? Everywhere);

    private sealed record RenameMeRequest(string? DisplayName);

    private sealed record CreatePartyRequest(Guid? Id, string? Name, string? Kind);

    private sealed record ChangePartyRequest(string? Name, string? Kind);

    private sealed record SetRoleRequest(string? Role);

    private sealed record InviteRequest(string? Role);

    private sealed record TokenRequest(string? Token);
}
