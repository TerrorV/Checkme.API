using System.ComponentModel.DataAnnotations;
using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Checkme.API;

/// <summary>
/// The list endpoints of api-v2.md under <c>/api/v2</c>: create list, get list, post ops, get changes,
/// and the event stream (<see cref="ListEventsEndpoint"/>).
/// Every error is an RFC 7807 problem document. A list id that is not a GUID does not match a route
/// and gets the same <c>404</c> as an unknown list.
/// </summary>
public static class ListEndpoints
{
    public static IEndpointRouteBuilder MapListEndpoints(this IEndpointRouteBuilder app)
    {
        var lists = app.MapGroup("/api/v2/lists").WithTags("Lists");

        // Results<...> does not describe its problem statuses; ProducesProblem lists them in openapi-v2.json.
        lists.MapPost("/", CreateList).WithName("CreateList")
            .ProducesProblem(StatusCodes.Status409Conflict);
        lists.MapGet("/{listId:guid}", GetList).WithName("GetList")
            .ProducesProblem(StatusCodes.Status404NotFound);
        lists.MapPost("/{listId:guid}/ops", PostOps).WithName("PostOps")
            .ProducesProblem(StatusCodes.Status404NotFound);
        lists.MapGet("/{listId:guid}/changes", GetChanges).WithName("GetChanges")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone);
        lists.MapListEvents();
        return app;
    }

    /// <summary><c>POST /lists</c>: <c>201</c> with the empty list, <c>409</c> when the id exists.</summary>
    internal static async Task<Results<Created<ListDto>, ProblemHttpResult, ValidationProblem>> CreateList(
        CreateListRequest? body,
        IListRepository repository,
        CancellationToken cancellationToken)
    {
        if (body?.Id == Guid.Empty)
        {
            return Invalid("id", "id must not be the empty GUID.");
        }

        var id = body?.Id ?? Guid.NewGuid();
        if (!await repository.CreateAsync(id, cancellationToken))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "List already exists.",
                detail: $"A list with id {id} already exists.");
        }

        return TypedResults.Created($"/api/v2/lists/{id}", new ListDto(id, 0, []));
    }

    /// <summary><c>GET /lists/{listId}</c>: <c>200</c> with live items only, <c>404</c> when unknown.</summary>
    internal static async Task<Results<Ok<ListDto>, ProblemHttpResult>> GetList(
        Guid listId,
        IListRepository repository,
        CancellationToken cancellationToken)
    {
        var list = await repository.GetAsync(listId, cancellationToken);
        return list is null ? ListNotFound(listId) : TypedResults.Ok(ListDto.From(list));
    }

    /// <summary>
    /// <c>POST /lists/{listId}/ops</c>: <c>200 { version, results }</c>, <c>400</c> for a malformed batch,
    /// <c>404</c> for an unknown list. A malformed batch is reported before the list is looked up.
    /// A batch that changed the list tells the event-stream subscribers its new version after it is stored.
    /// </summary>
    internal static async Task<Results<Ok<OpsResponse>, ProblemHttpResult, ValidationProblem>> PostOps(
        Guid listId,
        OpsRequest? body,
        IListRepository repository,
        ListEventNotifier notifier,
        CancellationToken cancellationToken)
    {
        if (body?.Ops is null)
        {
            return Invalid("ops", "ops is required.");
        }

        var (ops, errors) = ToOps(body.Ops);
        if (errors.Count == 0)
        {
            errors = OpValidator.Validate(ops);
        }

        if (errors.Count > 0)
        {
            return Invalid("ops", [.. errors]);
        }

        ApplyResult? result;
        try
        {
            result = await repository.ApplyAsync(listId, ops, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            // The domain re-validates the batch; anything it rejects is still the client's fault.
            return Invalid("ops", ex.Message);
        }

        if (result is null)
        {
            return ListNotFound(listId);
        }

        if (result.Changes.Count > 0)
        {
            notifier.Publish(listId, result.Version); // never throws or blocks
        }

        return TypedResults.Ok(new OpsResponse(result.Version, result.Results.Select(OpResultDto.From).ToList()));
    }

    /// <summary>
    /// <c>GET /lists/{listId}/changes?since={version}</c>: <c>200 { version, changes }</c> ascending,
    /// <c>400</c> when <c>since</c> is missing or negative, <c>404</c> for an unknown list, <c>410</c> when
    /// <c>since</c> is older than the retained change log (the client reloads the list instead).
    /// </summary>
    internal static async Task<Results<Ok<ChangesResponse>, ProblemHttpResult, ValidationProblem>> GetChanges(
        Guid listId,
        [Required] int? since, // only marks it required in openapi-v2.json; checked below
        IListRepository repository,
        CancellationToken cancellationToken)
    {
        if (since is not { } from || from < 0)
        {
            return Invalid("since", "since is required and must be a version of 0 or more.");
        }

        var changes = await repository.GetChangesAsync(listId, from, cancellationToken);
        if (changes is null)
        {
            return ListNotFound(listId);
        }

        if (changes.SinceTooOld)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status410Gone,
                title: "Changes are no longer available.",
                detail: $"since={from} is older than the retained change log of list {listId} (the oldest answerable since is "
                    + $"{changes.OldestSince}). Reload the list with GET /api/v2/lists/{listId}.");
        }

        return TypedResults.Ok(new ChangesResponse(changes.Version, changes.Changes.Select(ChangeDto.From).ToList()));
    }

    /// <summary>Maps wire ops to domain ops; reports fields the domain cannot represent as missing.</summary>
    private static (IReadOnlyList<Op> Ops, IReadOnlyList<string> Errors) ToOps(IReadOnlyList<OpDto?> dtos)
    {
        var ops = new List<Op>(dtos.Count);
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

            // A missing opId or itemId becomes Guid.Empty, which OpValidator reports as required.
            ops.Add(new Op(
                dto.OpId ?? Guid.Empty,
                type,
                dto.ItemId ?? Guid.Empty,
                dto.Name,
                dto.State,
                dto.Quantity,
                dto.Unit,
                dto.Barcode));
        }

        return (ops, errors);
    }

    private static ProblemHttpResult ListNotFound(Guid listId) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "List not found.",
            detail: $"There is no list with id {listId}.");

    private static ValidationProblem Invalid(string field, params string[] errors) =>
        TypedResults.ValidationProblem(
            new Dictionary<string, string[]> { [field] = errors },
            title: "The request is malformed.");
}
