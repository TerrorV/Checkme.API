using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using static Checkme.API.Problems;

namespace Checkme.API;

/// <summary>
/// The picture endpoints of api-v2.md under <c>/api/v2/lists/{listId}/pictures</c>: upload and read. An op
/// (<see cref="OpType.SetPicture"/>) gives a picture to an item, takes it away and so deletes it.
/// </summary>
public static class PictureEndpoints
{
    public static IEndpointRouteBuilder MapPictureEndpoints(this IEndpointRouteBuilder app)
    {
        var pictures = app.MapGroup("/api/v2/lists/{listId:guid}/pictures").WithTags("Pictures");
        pictures.MapPut("/{pictureId:guid}", PutPicture).WithName("PutPicture")
            .WithMetadata(new RequestSizeLimitAttribute(PictureContent.MaxBytes))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);
        pictures.MapGet("/{pictureId:guid}", GetPicture).WithName("GetPicture")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return app;
    }

    /// <summary>
    /// <c>PUT .../pictures/{pictureId}</c>: <c>201</c> stored, <c>200</c> when it is there already, <c>409</c> with a
    /// <c>reason</c>, <c>413</c>, <c>415</c>. The declared content type is not looked at. What can be told from the
    /// request alone is reported before the list is looked up.
    /// </summary>
    internal static async Task<Results<Created, Ok, ProblemHttpResult, ValidationProblem>> PutPicture(
        Guid listId,
        Guid pictureId,
        HttpRequest request,
        IPictureRepository repository,
        CancellationToken cancellationToken)
    {
        if (pictureId == Guid.Empty)
        {
            return Invalid("pictureId", "pictureId must not be the empty GUID.");
        }

        // Counted here to the byte: of a body sent in chunks the server would count what is around them, too.
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = null;
        }

        ReadOnlyMemory<byte> content;
        try
        {
            content = await ReadBody(request.Body, cancellationToken);
        }
        catch (BadHttpRequestException ex)
        {
            return TypedResults.Problem(statusCode: ex.StatusCode, title: "The request body could not be read.");
        }

        if (content.Length > PictureContent.MaxBytes)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status413PayloadTooLarge,
                title: Protection.TooLargeTitle,
                detail: Protection.TooLargeDetail(PictureContent.MaxBytes));
        }

        if (PictureContent.Detect(content.Span) is not { } type)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status415UnsupportedMediaType,
                title: "Not a picture.",
                detail: "The content is neither a JPEG nor a WebP picture.");
        }

        return await repository.StoreAsync(listId, pictureId, type, content, cancellationToken) switch
        {
            StorePictureResult.Stored => TypedResults.Created($"/api/v2/lists/{listId}/pictures/{pictureId}"),
            StorePictureResult.AlreadyStored => TypedResults.Ok(),
            StorePictureResult.IdTaken => Conflict("picture_exists", "The list has another picture with this id."),
            StorePictureResult.Full => Conflict("pictures_full", "There is no room for this picture: the pictures of the list would take too much space."),
            _ => ListEndpoints.ListNotFound(listId),
        };
    }

    /// <summary>
    /// <c>GET .../pictures/{pictureId}</c>: <c>200</c> with the bytes, <c>404</c>. A sender chose the bytes, so the
    /// headers keep a browser from taking them for anything but a picture; <c>no-store</c>, because the list may be
    /// closed to this reader tomorrow and the picture be removed.
    /// </summary>
    internal static async Task<Results<FileContentHttpResult, ProblemHttpResult>> GetPicture(
        Guid listId,
        Guid pictureId,
        HttpResponse response,
        IPictureRepository repository,
        CancellationToken cancellationToken)
    {
        if (await repository.GetAsync(listId, pictureId, cancellationToken) is not { } picture)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Picture not found.",
                detail: "There is no such list, or it has no such picture (any more).");
        }

        response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        response.Headers[HeaderNames.ContentSecurityPolicy] = "default-src 'none'; sandbox";
        response.Headers[HeaderNames.CacheControl] = "no-store";
        return TypedResults.Bytes(picture.Content, picture.Type switch
        {
            PictureType.Jpeg => "image/jpeg",
            PictureType.WebP => "image/webp",
            _ => throw new InvalidOperationException($"No content type for {picture.Type}."),
        });
    }

    /// <summary>The whole body; of one that is too long only the beginning, itself longer than a picture may be.</summary>
    private static async Task<ReadOnlyMemory<byte>> ReadBody(Stream body, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while (content.Length <= PictureContent.MaxBytes && (read = await body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            content.Write(buffer, 0, read);
        }

        return content.ToArray();
    }

    private static ProblemHttpResult Conflict(string reason, string detail) => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "The picture was not stored.",
        detail: detail,
        extensions: new Dictionary<string, object?> { ["reason"] = reason });
}
