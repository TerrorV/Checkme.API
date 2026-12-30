using System.Text.Json;
using System.Text.Json.Serialization;
using Checkme.Accounts;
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

    /// <summary>What Checkme.API takes at most (api-v2.md); for an upload that does not say how long it is.</summary>
    private const long MaxPictureBytes = 1024 * 1024;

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
        var (refusal, partyId) = await RefuseOpeningAsync(context, kind, id);
        return refusal is null && partyId is not null && kind == DocumentKind.List && HttpMethods.IsPut(context.Request.Method)
            && call is [var pictures, var picture] && pictures.Equals("pictures", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParse(picture, out var pictureId)
                ? await RefusePictureAsync(context, partyId.Value, id, pictureId)
                : refusal;
    }

    /// <summary>
    /// Is there room for one more picture in the lists of the party ("Limits")? Checkme.API knows nothing of parties, so it
    /// is asked for what their pictures take. This one does not count: it may be a repeated request.
    /// </summary>
    private static async Task<IResult?> RefusePictureAsync(HttpContext context, Guid partyId, Guid listId, Guid pictureId)
    {
        if (context.RequestServices.GetRequiredService<AccountsSettings>().Limits.PictureBytesPerParty is not { } most)
        {
            return null;
        }

        var lists = await context.RequestServices.GetRequiredService<DocumentStore>().ListIdsAsync(partyId, context.RequestAborted);
        var checkme = context.RequestServices.GetRequiredService<CheckmeInternal>();
        if (await checkme.GetPictureBytesAsync(lists, listId, pictureId, context.RequestAborted) is not { } used)
        {
            return AccountProblems.ServiceUnavailable();
        }

        return used + (context.Request.ContentLength ?? MaxPictureBytes) > most ? AccountProblems.PicturesFull() : null;
    }

    /// <summary>Null when the call may go on, and the party that has registered the document, if any.</summary>
    private static async Task<(IResult? Refusal, Guid? PartyId)> RefuseOpeningAsync(HttpContext context, DocumentKind kind, Guid id)
    {
        var session = context.Features.Get<Session>();
        var grant = await FindGrantAsync(context, id, session);
        return (Refuse(), grant?.PartyId);

        IResult? Refuse()
        {
            if (grant is null)
            {
                // Made before accounts: the id is the secret, unless the operator has closed these.
                return context.RequestServices.GetRequiredService<AccountsSettings>().CloseUnregistered ? AccountProblems.NotFound() : null;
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

        if (!AccountEndpoints.HasBody(context))
        {
            return AccountProblems.NotRegistered(); // Checkme.API would make up an id
        }

        var (body, problem) = await AccountEndpoints.ReadBody<CreateRequest>(context.Request, context.RequestAborted);
        if (body is null)
        {
            return problem;
        }

        if (body.Id is not { } id)
        {
            return AccountProblems.NotRegistered();
        }

        // From before the check until the answer, see CreatingCalls. If the party goes in between, the check says so.
        var creating = context.RequestServices.GetRequiredService<CreatingCalls>();
        creating.Begin(id);
        context.Response.OnCompleted(() =>
        {
            creating.End(id);
            return Task.CompletedTask;
        });
        if (await FindGrantAsync(context, id, session) is not { Ended: false, CallerIsMember: true } grant || grant.Kind != kind)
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
