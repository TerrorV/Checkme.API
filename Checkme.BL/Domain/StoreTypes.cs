namespace Checkme.BL.Domain;

/// <summary>A section of a store (stores-v2.md Section). Its place in <see cref="Store.Sections"/> is the walking order.</summary>
public sealed record Section(Guid Id, string Name);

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
    string? Barcode = null)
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
