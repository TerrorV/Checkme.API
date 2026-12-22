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
/// attributes only describe the fields in openapi-v2.json and <see cref="StoreOpValidator"/> checks them.
/// </summary>
public sealed record StoreOpDto(
    [property: Required] Guid? OpId,
    [property: Required] StoreOpType? Type,
    Guid? SectionId,
    string? Name,
    Guid? BeforeSectionId,
    [property: RegularExpression("^[0-9]{8,14}$")] string? Barcode);

public sealed record SectionDto(Guid Id, string Name)
{
    public static SectionDto From(Section section) => new(section.Id, section.Name);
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
    IReadOnlyList<PlacementDto> Placements)
{
    public static StoreDto From(Store store) => new(
        store.Id,
        store.Version,
        store.Name,
        store.Sections.Select(SectionDto.From).ToList(),
        store.Placements.Select(PlacementDto.From).ToList());
}

public sealed record StoreOpResultDto(Guid OpId, StoreOpStatus Status, string? Reason)
{
    public static StoreOpResultDto From(StoreOpResult result) => new(result.OpId, result.Status, result.Reason);
}

public sealed record StoreOpsResponse(int Version, IReadOnlyList<StoreOpResultDto> Results);
