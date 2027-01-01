namespace Checkme.BL.Domain;

/// <summary>A section of a store (stores-v2.md Section). Its place in <see cref="Store.Sections"/> is the walking order.</summary>
/// <param name="Id">Section id.</param>
/// <param name="Name">Unique within the store, ignoring case.</param>
/// <param name="Box">Where the section is on the map; null when it is not drawn. Only a store with a map has boxes.</param>
/// <param name="Aisle">Number of the aisle the section is in, which others may share; null when it has none (rule 9).</param>
public sealed record Section(Guid Id, string Name, Box? Box = null, int? Aisle = null);

/// <summary>The grid a store's layout is drawn on (stores-v2.md Map).</summary>
public sealed record StoreMap(int Columns, int Rows, Cell? Entrance = null)
{
    /// <summary>Rule 7: whether the cell is on the grid.</summary>
    public bool Contains(Cell cell) =>
        cell.X >= 0 && cell.X < Columns && cell.Y >= 0 && cell.Y < Rows;

    /// <summary>Rule 7: whether the whole box is on the grid. Subtracts, as adding could overflow.</summary>
    public bool Contains(Box box) =>
        box.X >= 0 && box.X <= Columns - box.Width && box.Y >= 0 && box.Y <= Rows - box.Height;
}

/// <summary>A grid cell, counted from 0 at the top left.</summary>
public sealed record Cell(int X, int Y);

/// <summary>The rectangle a section covers on the map, in grid cells (stores-v2.md Box).</summary>
public sealed record Box(int X, int Y, int Width, int Height);

/// <summary>Where a product is found (stores-v2.md Placement). The name identifies it within a store, ignoring case.</summary>
public sealed record Placement(string Name, string? Barcode, Guid SectionId);

/// <summary>Kind of store operation (stores-v2.md StoreOp.type).</summary>
public enum StoreOpType
{
    RenameStore,
    AddSection,
    RenameSection,
    MoveSection,
    RemoveSection,
    Place,
    Unplace,
    SetMap,
    SetBox,
    SetAisle,
}

/// <summary>Outcome of one store operation (stores-v2.md StoreOpResult.status).</summary>
public enum StoreOpStatus
{
    Applied,
    Duplicate,
    Noop,
    Rejected,
}

/// <summary>Reason strings carried by rejected <see cref="StoreOpResult"/>s.</summary>
public static class StoreOpReasons
{
    /// <summary>Rule 2: another section already has the requested name.</summary>
    public const string NameTaken = "name_taken";

    /// <summary>Rule 3: the section, or the one to put it before, does not exist or has been removed.</summary>
    public const string NotFound = "not_found";

    /// <summary>Rule 8: the store already holds the most sections or placements it may.</summary>
    public const string StoreFull = "store_full";

    /// <summary>Rule 7: a box needs a map to be on.</summary>
    public const string NoMap = "no_map";

    /// <summary>Rule 7: a box or the entrance would be outside the map.</summary>
    public const string OutOfBounds = "out_of_bounds";
}

/// <summary>
/// One operation of a batch. A flat shape mirroring the JSON union in stores-v2.md; which fields matter depends on
/// <see cref="Type"/>, and <see cref="StoreOpValidator"/> checks them.
/// </summary>
public sealed record StoreOp(
    Guid OpId,
    StoreOpType Type,
    Guid? SectionId = null,
    string? Name = null,
    Guid? BeforeSectionId = null,
    string? Barcode = null,
    StoreMap? Map = null,
    Box? Box = null,
    int? Aisle = null)
{
    public static StoreOp RenameStore(Guid opId, string name) =>
        new(opId, StoreOpType.RenameStore, Name: name);

    /// <summary>Without <paramref name="beforeSectionId"/> the section goes to the end.</summary>
    public static StoreOp AddSection(Guid opId, Guid sectionId, string name, Guid? beforeSectionId = null) =>
        new(opId, StoreOpType.AddSection, sectionId, name, beforeSectionId);

    public static StoreOp RenameSection(Guid opId, Guid sectionId, string name) =>
        new(opId, StoreOpType.RenameSection, sectionId, name);

    /// <summary>Without <paramref name="beforeSectionId"/> the section goes to the end.</summary>
    public static StoreOp MoveSection(Guid opId, Guid sectionId, Guid? beforeSectionId = null) =>
        new(opId, StoreOpType.MoveSection, sectionId, BeforeSectionId: beforeSectionId);

    public static StoreOp RemoveSection(Guid opId, Guid sectionId) =>
        new(opId, StoreOpType.RemoveSection, sectionId);

    /// <summary>Without <paramref name="barcode"/> an existing placement keeps the one it has.</summary>
    public static StoreOp Place(Guid opId, string name, Guid sectionId, string? barcode = null) =>
        new(opId, StoreOpType.Place, sectionId, name, Barcode: barcode);

    public static StoreOp Unplace(Guid opId, string name) =>
        new(opId, StoreOpType.Unplace, Name: name);

    /// <summary>Without <paramref name="map"/> the map and every box are removed.</summary>
    public static StoreOp SetMap(Guid opId, StoreMap? map = null) =>
        new(opId, StoreOpType.SetMap, Map: map);

    /// <summary>Without <paramref name="box"/> the section is taken off the map.</summary>
    public static StoreOp SetBox(Guid opId, Guid sectionId, Box? box = null) =>
        new(opId, StoreOpType.SetBox, sectionId, Box: box);

    /// <summary>Without <paramref name="aisle"/> the section is in no aisle.</summary>
    public static StoreOp SetAisle(Guid opId, Guid sectionId, int? aisle = null) =>
        new(opId, StoreOpType.SetAisle, sectionId, Aisle: aisle);
}

/// <summary>Result of one store operation (stores-v2.md StoreOpResult).</summary>
public sealed record StoreOpResult(Guid OpId, StoreOpStatus Status, string? Reason = null);

/// <summary>Outcome of <see cref="StoreOps.Apply"/> for one batch.</summary>
/// <param name="Version">The store version after the batch.</param>
/// <param name="Results">One result per op, in batch order.</param>
/// <param name="RecordedOps">
/// Results to store as applied ops (rule 1): every result of the batch except replays of an opId that was already
/// recorded.
/// </param>
public sealed record StoreApplyResult(
    int Version,
    IReadOnlyList<StoreOpResult> Results,
    IReadOnlyList<StoreOpResult> RecordedOps);
