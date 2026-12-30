using System.Security.Cryptography;
using System.Text;
using Checkme.DAL.Abstract;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using static Checkme.API.Problems;

namespace Checkme.API;

/// <summary>Configuration section <c>Access</c>.</summary>
public sealed class InternalAccessOptions
{
    public const string Section = "Access";

    /// <summary>The key the gateway sends with its own calls. None: <c>/api/internal</c> does not exist.</summary>
    public string? ApiKey { get; set; }
}

/// <summary>
/// The internal calls of api-v2.md under <c>/api/internal</c>. They are for the gateway, which has the key and forwards no
/// call to this path. Not in openapi-v2.json. The IDs are in the body, because a path ends up in logs.
/// </summary>
public static class InternalEndpoints
{
    public const string KeyHeader = "X-Api-Key";
    private const string Path = "/api/internal";

    public static IEndpointRouteBuilder MapInternalEndpoints(this IEndpointRouteBuilder app)
    {
        var calls = app.MapGroup(Path).ExcludeFromDescription().AddEndpointFilter(RequireKey);
        calls.MapPost("/delete-documents", DeleteDocuments);
        calls.MapPost("/picture-bytes", GetPictureBytes);
        return app;
    }

    /// <summary>Is this one of the gateway's own calls, with the right key?</summary>
    internal static bool IsFromGateway(HttpContext context) =>
        context.Request.Path.StartsWithSegments(Path) && KeyOf(context) is { } key && HasKey(context, key);

    private static async ValueTask<object?> RequireKey(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        if (KeyOf(context) is not { } key)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound);
        }

        return HasKey(context, key) ? await next(invocation) : TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized);
    }

    private static string? KeyOf(HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptions<InternalAccessOptions>>().Value.ApiKey is { } key && !string.IsNullOrWhiteSpace(key)
            ? key.Trim()
            : null;

    private static bool HasKey(HttpContext context, string key) =>
        context.Request.Headers[KeyHeader] is [{ } sent]
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sent), Encoding.UTF8.GetBytes(key));

    /// <summary>
    /// <c>204</c> when nothing of them is left (with <c>more</c>: but for traces, which the last call removes), <c>503</c>
    /// when the call has to be repeated.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult, ValidationProblem>> DeleteDocuments(
        DeleteDocumentsRequest body, IDocumentEraser eraser, CancellationToken cancellationToken)
    {
        if (body.Lists is null || body.Stores is null)
        {
            return Invalid(body.Lists is null ? "lists" : "stores", "A list of IDs is required.");
        }

        return await eraser.EraseAsync(body.Lists, body.Stores, body.More, cancellationToken)
            ? TypedResults.NoContent()
            : TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Not everything could be deleted. Repeat the call.");
    }

    private static async Task<Results<Ok<PictureBytesResponse>, ValidationProblem>> GetPictureBytes(
        PictureBytesRequest body, IPictureRepository pictures, CancellationToken cancellationToken) =>
        body.Lists is null
            ? Invalid("lists", "A list of IDs is required.")
            : TypedResults.Ok(new PictureBytesResponse(
                await pictures.GetSizeAsync(body.Lists, body.Except?.List, body.Except?.Picture, cancellationToken)));

    private sealed record DeleteDocumentsRequest(IReadOnlyCollection<Guid>? Lists, IReadOnlyCollection<Guid>? Stores, bool More = false);

    private sealed record PictureBytesRequest(IReadOnlyCollection<Guid>? Lists, PictureOfList? Except);

    private sealed record PictureOfList(Guid List, Guid Picture);

    private sealed record PictureBytesResponse(long Bytes);
}
