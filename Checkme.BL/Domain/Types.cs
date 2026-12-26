namespace Checkme.BL.Domain;

/// <summary>State of an item (api-v2.md: "outstanding" | "done").</summary>
public enum ItemState
{
    Outstanding,
    Done,
}

/// <summary>Unit of an item's quantity (api-v2.md: "pcs" | "g" | "kg" | "ml" | "l").</summary>
public enum Unit
{
    Pcs,
    G,
    Kg,
    Ml,
    L,
}

/// <summary>Kind of operation (api-v2.md Op.type).</summary>
public enum OpType
{
    Add,
    Rename,
    SetState,
    SetQuantity,
    Remove,
    SetBarcode,
    SetPicture,
}

/// <summary>Outcome of one operation (api-v2.md OpResult.status).</summary>
public enum OpStatus
{
    Applied,
    Duplicate,
    Merged,
    Noop,
    Rejected,
}

/// <summary>Kind of a recorded change (api-v2.md Change.kind).</summary>
public enum ChangeKind
{
    Added,
    Renamed,
    StateChanged,

    /// <summary>
    /// The quantity, unit, barcode or picture changed. A barcode or picture has no kind of its own: consumers of the
    /// v2 feed reject kinds they do not know, and the item snapshot tells what changed.
    /// </summary>
    QuantityChanged,
    Removed,
}

/// <summary>Reason strings carried by rejected <see cref="OpResult"/>s.</summary>
public static class OpReasons
{
    /// <summary>Rule 5: another live item already has the requested name.</summary>
    public const string NameTaken = "name_taken";

    /// <summary>Rule 6: the item does not exist or has been removed.</summary>
    public const string NotFound = "not_found";

    /// <summary>Rule 10: the list already holds <see cref="ListOps.MaxLiveItems"/> live items.</summary>
    public const string ListFull = "list_full";

    /// <summary>Rule 11: the list has no picture with this id.</summary>
    public const string PictureNotFound = "picture_not_found";
}

/// <summary>
/// An item as a value. <see cref="Removed"/> is the persistence flag for rule 6 (removal is final);
/// the API never shows removed items in a list.
/// </summary>
public sealed record Item(
    Guid Id,
    string Name,
    ItemState State,
    decimal? Quantity,
    Unit? Unit,
    DateTimeOffset UpdatedAt,
    bool Removed = false,
    string? Barcode = null,
    Guid? Picture = null);

/// <summary>
/// One operation of a batch. A flat shape mirroring the JSON union in api-v2.md; which fields
/// matter depends on <see cref="Type"/>, and <see cref="OpValidator"/> checks them.
/// For <see cref="OpType.SetQuantity"/>, both <see cref="Quantity"/> and <see cref="Unit"/> absent clears the amount;
/// for <see cref="OpType.SetBarcode"/>, an absent <see cref="Barcode"/> clears the barcode, and
/// for <see cref="OpType.SetPicture"/> an absent <see cref="Picture"/> the picture.
/// </summary>
public sealed record Op(
    Guid OpId,
    OpType Type,
    Guid ItemId,
    string? Name = null,
    ItemState? State = null,
    decimal? Quantity = null,
    Unit? Unit = null,
    string? Barcode = null,
    Guid? Picture = null)
{
    public static Op Add(Guid opId, Guid itemId, string name, decimal? quantity = null, Unit? unit = null, string? barcode = null) =>
        new(opId, OpType.Add, itemId, Name: name, Quantity: quantity, Unit: unit, Barcode: barcode);

    public static Op Rename(Guid opId, Guid itemId, string name) =>
        new(opId, OpType.Rename, itemId, Name: name);

    public static Op SetState(Guid opId, Guid itemId, ItemState state) =>
        new(opId, OpType.SetState, itemId, State: state);

    public static Op SetQuantity(Guid opId, Guid itemId, decimal? quantity = null, Unit? unit = null) =>
        new(opId, OpType.SetQuantity, itemId, Quantity: quantity, Unit: unit);

    public static Op SetBarcode(Guid opId, Guid itemId, string? barcode = null) =>
        new(opId, OpType.SetBarcode, itemId, Barcode: barcode);

    public static Op SetPicture(Guid opId, Guid itemId, Guid? picture = null) =>
        new(opId, OpType.SetPicture, itemId, Picture: picture);

    public static Op Remove(Guid opId, Guid itemId) =>
        new(opId, OpType.Remove, itemId);
}

/// <summary>Result of one operation (api-v2.md OpResult).</summary>
public sealed record OpResult(Guid OpId, OpStatus Status, Guid ItemId, string? Reason = null);

/// <summary>
/// One entry of the change log. <see cref="Item"/> is the item as it is after the change.
/// </summary>
public sealed record Change(string ChangeId, int Version, ChangeKind Kind, Item Item, DateTimeOffset At)
{
    /// <summary>api-v2.md: <c>changeId</c> is <c>"{listId}:{version}"</c>.</summary>
    public static string IdFor(Guid listId, int version) => $"{listId}:{version}";
}

/// <summary>Outcome of <see cref="ListOps.Apply"/> for one batch.</summary>
/// <param name="Version">The list version after the batch.</param>
/// <param name="Results">One result per op, in batch order.</param>
/// <param name="Changes">The changes recorded by the batch, in version order.</param>
/// <param name="RecordedOps">
/// Results to store as applied ops (rule 2): every result of the batch except replays of an
/// opId that was already recorded.
/// </param>
public sealed record ApplyResult(
    int Version,
    IReadOnlyList<OpResult> Results,
    IReadOnlyList<Change> Changes,
    IReadOnlyList<OpResult> RecordedOps);
