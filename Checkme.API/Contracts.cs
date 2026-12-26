using System.ComponentModel.DataAnnotations;
using Checkme.BL.Domain;

namespace Checkme.API;

// Wire shapes of api-v2.md. Serialised camelCase with enums as camelCase strings (see Program.cs);
// absent optional fields are left out of responses.

/// <summary><c>POST /lists</c> body. Optional, as is its <c>id</c>.</summary>
public sealed record CreateListRequest(Guid? Id);

/// <summary><c>POST /lists/{listId}/ops</c> body.</summary>
public sealed record OpsRequest([property: Required, Length(1, 100)] IReadOnlyList<OpDto?>? Ops);

/// <summary>
/// One op as received. Every field is nullable so a missing field is reported as a 400 instead of
/// silently defaulting; <see cref="ListEndpoints"/> maps it to <see cref="Op"/>. The attributes only describe the
/// fields in openapi-v2.json; <see cref="OpValidator"/> checks them.
/// </summary>
public sealed record OpDto(
    [property: Required] Guid? OpId,
    [property: Required] OpType? Type,
    [property: Required] Guid? ItemId,
    string? Name,
    ItemState? State,
    decimal? Quantity,
    Unit? Unit,
    [property: RegularExpression("^[0-9]{8,14}$")] string? Barcode,
    Guid? Picture);

public sealed record ItemDto(
    Guid Id,
    string Name,
    ItemState State,
    decimal? Quantity,
    Unit? Unit,
    [property: RegularExpression("^[0-9]{8,14}$")] string? Barcode,
    Guid? Picture,
    DateTime UpdatedAt)
{
    public static ItemDto From(Item item) =>
        new(item.Id, item.Name, item.State, item.Quantity, item.Unit, item.Barcode, item.Picture, item.UpdatedAt.UtcDateTime);
}

public sealed record ListDto(Guid Id, int Version, IReadOnlyList<ItemDto> Items)
{
    public static ListDto From(List list) =>
        new(list.Id, list.Version, list.LiveItems.Select(ItemDto.From).ToList());
}

public sealed record OpResultDto(Guid OpId, OpStatus Status, Guid ItemId, string? Reason)
{
    public static OpResultDto From(OpResult result) => new(result.OpId, result.Status, result.ItemId, result.Reason);
}

public sealed record OpsResponse(int Version, IReadOnlyList<OpResultDto> Results);

public sealed record ChangeDto(string ChangeId, int Version, ChangeKind Kind, ItemDto Item, DateTime At)
{
    public static ChangeDto From(Change change) =>
        new(change.ChangeId, change.Version, change.Kind, ItemDto.From(change.Item), change.At.UtcDateTime);
}

public sealed record ChangesResponse(int Version, IReadOnlyList<ChangeDto> Changes);
