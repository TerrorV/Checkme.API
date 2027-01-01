using System.ComponentModel.DataAnnotations;
using Checkme.BL.Domain;

namespace Checkme.API;

// Wire shapes of stores-v2.md, serialised like those of api-v2.md (Contracts.cs).

/// <summary><c>POST /stores</c> body; <c>id</c> is optional.</summary>
public sealed record CreateStoreRequest(Guid? Id, [property: Required] string? Name);

/// <summary><c>POST /stores/{storeId}/ops</c> body.</summary>
public sealed record StoreOpsRequest([property: Required, Length(1, 100)] IReadOnlyList<StoreOpDto?>? Ops);

/// <summary>
/// One op as received. As in <see cref="OpDto"/>, every field is nullable so a missing one is reported as a 400; the
/// attributes only describe the fields in openapi-v2.json. <see cref="StoreEndpoints"/> reports missing numbers of a
/// map or box, <see cref="StoreOpValidator"/> checks the rest.
/// </summary>
public sealed record StoreOpDto(
    [property: Required] Guid? OpId,
    [property: Required] StoreOpType? Type,
    Guid? SectionId,
    string? Name,
    Guid? BeforeSectionId,
    [property: RegularExpression("^[0-9]{8,14}$")] string? Barcode,
    MapDto? Map,
    BoxDto? Box,
    [property: Range(StoreOpValidator.MinAisle, StoreOpValidator.MaxAisle)] int? Aisle);

// Used in requests and responses, so that a client can send back what it read. The numbers are nullable for requests
// only, as in StoreOpDto; a response always has them.

public sealed record MapDto(
    [property: Required, Range(StoreOpValidator.MinMapSide, StoreOpValidator.MaxMapSide)] int? Columns,
    [property: Required, Range(StoreOpValidator.MinMapSide, StoreOpValidator.MaxMapSide)] int? Rows,
    CellDto? Entrance)
{
    public static MapDto From(StoreMap map) =>
        new(map.Columns, map.Rows, map.Entrance is { } entrance ? new CellDto(entrance.X, entrance.Y) : null);
}

public sealed record CellDto([property: Required] int? X, [property: Required] int? Y);

public sealed record BoxDto(
    [property: Required] int? X,
    [property: Required] int? Y,
    [property: Required, Range(1, int.MaxValue)] int? Width,
    [property: Required, Range(1, int.MaxValue)] int? Height)
{
    public static BoxDto From(Box box) => new(box.X, box.Y, box.Width, box.Height);
}

public sealed record SectionDto(
    Guid Id,
    string Name,
    BoxDto? Box,
    [property: Range(StoreOpValidator.MinAisle, StoreOpValidator.MaxAisle)] int? Aisle)
{
    public static SectionDto From(Section section) =>
        new(section.Id, section.Name, section.Box is { } box ? BoxDto.From(box) : null, section.Aisle);
}

public sealed record PlacementDto(
    string Name,
    [property: RegularExpression("^[0-9]{8,14}$")] string? Barcode,
    Guid SectionId)
{
    public static PlacementDto From(Placement placement) => new(placement.Name, placement.Barcode, placement.SectionId);
}

public sealed record StoreDto(
    Guid Id,
    int Version,
    string Name,
    IReadOnlyList<SectionDto> Sections,
    IReadOnlyList<PlacementDto> Placements,
    MapDto? Map)
{
    public static StoreDto From(Store store) => new(
        store.Id,
        store.Version,
        store.Name,
        store.Sections.Select(SectionDto.From).ToList(),
        store.Placements.Select(PlacementDto.From).ToList(),
        store.Map is { } map ? MapDto.From(map) : null);
}

public sealed record StoreOpResultDto(Guid OpId, StoreOpStatus Status, string? Reason)
{
    public static StoreOpResultDto From(StoreOpResult result) => new(result.OpId, result.Status, result.Reason);
}

public sealed record StoreOpsResponse(int Version, IReadOnlyList<StoreOpResultDto> Results);
