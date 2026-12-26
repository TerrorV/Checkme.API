using System.Text.Json;
using System.Text.Json.Serialization;
using Checkme.Accounts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// Decides which calls to <c>/api/v2</c> reach Checkme.API (accounts-v1.md, "Forwarded calls"). Checkme.API itself
/// lets in anyone who has an id, so what is forwarded is exactly what was checked: the path and the body of a
/// creating call are written anew from the values read here, and a path of any other shape goes nowhere.
/// </summary>
internal static class DocumentGate
{
    private const string Api = "/api/v2";

    /// <summary>Goes after the session is known and before the call is forwarded.</summary>
    public static async Task Middleware(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Path.StartsWithSegments(Api, out var rest)
            && await RefuseAsync(context, rest.Value ?? "") is { } refusal)
        {
            context.Response.Headers.CacheControl = "no-store";
            await refusal.ExecuteAsync(context);
            return;
        }

        await next(context);
    }

    /// <summary>Null when the call may go on.</summary>
    private static async Task<IResult?> RefuseAsync(HttpContext context, string path)
    {
        // Checkme.API's routes take one slash at the end.
        var segments = (path.EndsWith('/') ? path[..^1] : path).Split('/');
        if (segments is not ["", var collection, .. var inside])
        {
            return AccountProblems.NotFound();
        }

        DocumentKind kind;
        if (collection.Equals("lists", StringComparison.OrdinalIgnoreCase))
        {
            (kind, collection) = (DocumentKind.List, "lists");
        }
        else if (collection.Equals("stores", StringComparison.OrdinalIgnoreCase))
        {
            (kind, collection) = (DocumentKind.Store, "stores");
        }
        else
        {
            return AccountProblems.NotFound();
        }

        if (inside is not [var idText, .. var call])
        {
            context.Request.Path = $"{Api}/{collection}";
            return HttpMethods.IsPost(context.Request.Method) ? await RefuseCreatingAsync(context, kind) : null;
        }

        if (!Guid.TryParse(idText, out var id) || !call.All(IsPlain))
        {
            return AccountProblems.NotFound();
        }

        context.Request.Path = string.Join('/', [$"{Api}/{collection}/{id}", .. call]);
        return await RefuseOpeningAsync(context, kind, id);
    }

    private static async Task<IResult?> RefuseOpeningAsync(HttpContext context, DocumentKind kind, Guid id)
    {
        var session = context.Features.Get<Session>();
        var grant = await FindGrantAsync(context, id, session);
        if (grant is null)
        {
            return null; // made before accounts: the id is the secret
        }

        if (grant.Ended || grant.Kind != kind)
        {
            return AccountProblems.NotFound();
        }

        if (grant.Access == DocumentAccess.Link)
        {
            return null;
        }

        // From here on the session is what opens the document, so rule 2 applies.
        return session is null ? AccountProblems.SignedOut()
            : !IsRead(context.Request.Method) && !AccountEndpoints.IsFromApp(context) ? AccountProblems.BadOrigin()
            : !grant.CallerIsMember ? AccountProblems.NotFound()
            : null;
    }

    private static async Task<IResult?> RefuseCreatingAsync(HttpContext context, DocumentKind kind)
    {
        var session = context.Features.Get<Session>();
        if (session is null)
        {
            return AccountProblems.SignedOut();
        }

        if (!AccountEndpoints.IsFromApp(context))
        {
            return AccountProblems.BadOrigin();
        }

        if (AccountEndpoints.LimitBody(context) is { } tooLarge)
        {
            return tooLarge;
        }

        if (context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody != true)
        {
            return AccountProblems.NotRegistered(); // Checkme.API would make up an id
        }

        var (body, problem) = await AccountEndpoints.ReadBody<CreateRequest>(context.Request, context.RequestAborted);
        if (body is null)
        {
            return problem;
        }

        if (body.Id is not { } id
            || await FindGrantAsync(context, id, session) is not { Ended: false, CallerIsMember: true } grant
            || grant.Kind != kind)
        {
            return AccountProblems.NotRegistered();
        }

        // Another reader could take another id from the same text, e.g. when it is named twice.
        var checkedBody = JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web);
        context.Request.Body = new MemoryStream(checkedBody);
        context.Request.ContentType = "application/json";
        context.Request.Headers.Remove(HeaderNames.ContentEncoding);
        context.Request.Headers.Remove(HeaderNames.TransferEncoding);
        context.Request.ContentLength = checkedBody.Length;
        return null;
    }

    private static Task<DocumentGrant?> FindGrantAsync(HttpContext context, Guid id, Session? session) =>
        context.RequestServices.GetRequiredService<DocumentStore>().FindGrantAsync(id, session?.AccountId, context.RequestAborted);

    internal static bool IsRead(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method);

    /// <summary>Letters, digits and hyphens only: nothing that anyone could read as a slash or a step upwards.</summary>
    private static bool IsPlain(string segment) =>
        segment.Length > 0 && segment.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// <summary>What Checkme.API takes to create a list (the id) or a store (id and name).</summary>
    private sealed record CreateRequest(
        Guid? Id, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name);
}
