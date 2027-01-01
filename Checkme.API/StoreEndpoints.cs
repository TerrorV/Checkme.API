using System.Globalization;
using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using static Checkme.API.Problems;

namespace Checkme.API;

/// <summary>
/// The store endpoints of stores-v2.md under <c>/api/v2</c>: create store, get store, post ops. Errors as for lists
/// (<see cref="ListEndpoints"/>): every one is a problem document, and a store id that is not a GUID gets the same
/// <c>404</c> as an unknown store.
/// </summary>
public static class StoreEndpoints
{
    public static IEndpointRouteBuilder MapStoreEndpoints(this IEndpointRouteBuilder app)
    {
        var stores = app.MapGroup("/api/v2/stores").WithTags("Stores");

        stores.MapPost("/", CreateStore).WithName("CreateStore")
            .ProducesProblem(StatusCodes.Status409Conflict);
        stores.MapGet("/{storeId:guid}", GetStore).WithName("GetStore")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);
        stores.MapPost("/{storeId:guid}/ops", PostOps).WithName("PostStoreOps")
            .ProducesProblem(StatusCodes.Status404NotFound);
        return app;
    }

    /// <summary><c>POST /stores</c>: <c>201</c> with the new store, <c>409</c> when the id exists.</summary>
    internal static async Task<Results<Created<StoreDto>, ProblemHttpResult, ValidationProblem>> CreateStore(
        CreateStoreRequest body,
        IStoreRepository repository,
        CancellationToken cancellationToken)
    {
        if (body.Id == Guid.Empty)
        {
            return Invalid("id", "id must not be the empty GUID.");
        }

        if (StoreOpValidator.CheckStoreName(body.Name) is { } nameError)
        {
            return Invalid("name", nameError);
        }

        var store = new Store(body.Id ?? Guid.NewGuid(), body.Name!.Trim());
        if (!await repository.CreateAsync(store.Id, store.Name, cancellationToken))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Store already exists.",
                detail: $"A store with id {store.Id} already exists.");
        }

        return TypedResults.Created($"/api/v2/stores/{store.Id}", StoreDto.From(store));
    }

    /// <summary>
    /// <c>GET /stores/{storeId}</c>: <c>200</c> with the store and its version as <c>ETag</c>, <c>304</c> when
    /// <c>If-None-Match</c> names that version, <c>404</c> when unknown.
    /// </summary>
    internal static async Task<Results<Ok<StoreDto>, StatusCodeHttpResult, ProblemHttpResult>> GetStore(
        Guid storeId,
        [FromHeader(Name = "If-None-Match")] string? ifNoneMatch,
        HttpResponse response,
        IStoreRepository repository,
        CancellationToken cancellationToken)
    {
        // Most reads find nothing new, so the version alone is looked up first.
        if (ifNoneMatch is not null
            && await repository.GetVersionAsync(storeId, cancellationToken) is { } version
            && Names(ifNoneMatch, ETagOf(version)))
        {
            response.GetTypedHeaders().ETag = ETagOf(version);
            return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        }

        var store = await repository.GetAsync(storeId, cancellationToken);
        if (store is null)
        {
            return StoreNotFound(storeId);
        }

        response.GetTypedHeaders().ETag = ETagOf(store.Version);
        return TypedResults.Ok(StoreDto.From(store));
    }

    /// <summary>
    /// <c>POST /stores/{storeId}/ops</c>: <c>200 { version, results }</c>, <c>400</c> for a malformed batch,
    /// <c>404</c> for an unknown store. A malformed batch is reported before the store is looked up.
    /// </summary>
    internal static async Task<Results<Ok<StoreOpsResponse>, ProblemHttpResult, ValidationProblem>> PostOps(
        Guid storeId,
        StoreOpsRequest body,
        IStoreRepository repository,
        CancellationToken cancellationToken)
    {
        if (body.Ops is null)
        {
            return Invalid("ops", "ops is required.");
        }

        var (ops, errors) = ToOps(body.Ops);
        if (errors.Count == 0)
        {
            errors = StoreOpValidator.Validate(ops);
        }

        if (errors.Count > 0)
        {
            return Invalid("ops", [.. errors]);
        }

        var result = await repository.ApplyAsync(storeId, ops, cancellationToken);
        return result is null
            ? StoreNotFound(storeId)
            : TypedResults.Ok(new StoreOpsResponse(result.Version, result.Results.Select(StoreOpResultDto.From).ToList()));
    }

    /// <summary>Maps wire ops to domain ops; reports fields the domain cannot represent as missing.</summary>
    private static (IReadOnlyList<StoreOp> Ops, IReadOnlyList<string> Errors) ToOps(IReadOnlyList<StoreOpDto?> dtos)
    {
        var ops = new List<StoreOp>(dtos.Count);
        var errors = new List<string>();
        for (var i = 0; i < dtos.Count; i++)
        {
            var dto = dtos[i];
            if (dto is null)
            {
                errors.Add($"ops[{i}]: op is missing.");
                continue;
            }

            if (dto.Type is not { } type)
            {
                errors.Add($"ops[{i}]: type is required.");
                continue;
            }

            // Fields that the op type does not use are ignored, whatever they hold.
            StoreMap? map = null;
            if (type == StoreOpType.SetMap && !TryToMap(dto.Map, out map))
            {
                errors.Add($"ops[{i}]: map needs columns and rows, and its entrance x and y.");
                continue;
            }

            Box? box = null;
            if (type == StoreOpType.SetBox && !TryToBox(dto.Box, out box))
            {
                errors.Add($"ops[{i}]: box needs x, y, width and height.");
                continue;
            }

            // A missing opId becomes Guid.Empty, which StoreOpValidator reports as required.
            ops.Add(new StoreOp(
                dto.OpId ?? Guid.Empty, type, dto.SectionId, dto.Name, dto.BeforeSectionId, dto.Barcode, map, box, dto.Aisle));
        }

        return (ops, errors);
    }

    /// <summary>False when a number is missing. An absent map is fine: it means that there is none.</summary>
    private static bool TryToMap(MapDto? dto, out StoreMap? map)
    {
        map = null;
        if (dto is null)
        {
            return true;
        }

        Cell? entrance = null;
        if (dto.Entrance is { } cell)
        {
            if (cell is not { X: { } x, Y: { } y })
            {
                return false;
            }

            entrance = new Cell(x, y);
        }

        if (dto is not { Columns: { } columns, Rows: { } rows })
        {
            return false;
        }

        map = new StoreMap(columns, rows, entrance);
        return true;
    }

    /// <summary>False when a number is missing. An absent box is fine: it means that there is none.</summary>
    private static bool TryToBox(BoxDto? dto, out Box? box)
    {
        box = dto is { X: { } x, Y: { } y, Width: { } width, Height: { } height } ? new Box(x, y, width, height) : null;
        return dto is null || box is not null;
    }

    private static EntityTagHeaderValue ETagOf(int version) =>
        new($"\"{version.ToString(CultureInfo.InvariantCulture)}\"");

    /// <summary>RFC 9110 If-None-Match: a list of tags compared weakly, or <c>*</c>. A malformed header names nothing.</summary>
    private static bool Names(string ifNoneMatch, EntityTagHeaderValue current) =>
        EntityTagHeaderValue.TryParseList([ifNoneMatch], out var tags)
        && tags.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(current, useStrongComparison: false));

    private static ProblemHttpResult StoreNotFound(Guid storeId) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Store not found.",
            detail: $"There is no store with id {storeId}.");
}
