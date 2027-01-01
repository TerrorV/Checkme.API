namespace Checkme.BL.Domain;

/// <summary>
/// Shape checks from stores-v2.md that make a request malformed (HTTP 400): batch size, required fields per op type,
/// name length, barcode format, map and box size, aisle number.
/// </summary>
public static class StoreOpValidator
{
    public const int MaxStoreNameLength = 100;
    public const int MaxSectionNameLength = 60;
    public const int MaxPlacementNameLength = OpValidator.MaxNameLength;
    public const int MinMapSide = 4;
    public const int MaxMapSide = 40;
    public const int MinAisle = 1;
    public const int MaxAisle = 99;

    /// <summary>Returns one message per problem; empty when the batch is well formed.</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<StoreOp> ops) => OpValidator.ValidateBatch(ops, ValidateOp);

    /// <summary>The problem with a store name, or null when it is well formed.</summary>
    public static string? CheckStoreName(string? name) => CheckName(name, MaxStoreNameLength);

    private static IEnumerable<string> ValidateOp(StoreOp op)
    {
        if (op.OpId == Guid.Empty)
        {
            yield return "opId is required.";
        }

        if (!Enum.IsDefined(op.Type))
        {
            yield return "type is unknown.";
            yield break;
        }

        if (op.Type is not (StoreOpType.RenameStore or StoreOpType.Unplace or StoreOpType.SetMap)
            && (op.SectionId is null || op.SectionId == Guid.Empty))
        {
            yield return "sectionId is required.";
        }

        if (op.Type is StoreOpType.AddSection or StoreOpType.MoveSection && op.BeforeSectionId == Guid.Empty)
        {
            yield return "beforeSectionId must not be the empty GUID.";
        }

        int? maxNameLength = op.Type switch
        {
            StoreOpType.RenameStore => MaxStoreNameLength,
            StoreOpType.AddSection or StoreOpType.RenameSection => MaxSectionNameLength,
            StoreOpType.Place or StoreOpType.Unplace => MaxPlacementNameLength,
            _ => null,
        };
        if (maxNameLength is { } max && CheckName(op.Name, max) is { } nameError)
        {
            yield return nameError;
        }

        if (op.Type == StoreOpType.Place && op.Barcode is { } barcode && OpValidator.CheckBarcode(barcode) is { } barcodeError)
        {
            yield return barcodeError;
        }

        // A position outside the map is not malformed: rule 7 rejects it as out_of_bounds.
        if (op.Type == StoreOpType.SetMap && op.Map is { } map && !(IsMapSide(map.Columns) && IsMapSide(map.Rows)))
        {
            yield return $"map must have {MinMapSide} to {MaxMapSide} columns and rows.";
        }

        if (op.Type == StoreOpType.SetBox && op.Box is { } box && (box.Width < 1 || box.Height < 1))
        {
            yield return "box must have a width and height of at least 1.";
        }

        if (op.Type == StoreOpType.SetAisle && op.Aisle is < MinAisle or > MaxAisle)
        {
            yield return $"aisle must be {MinAisle} to {MaxAisle}.";
        }
    }

    private static bool IsMapSide(int cells) => cells is >= MinMapSide and <= MaxMapSide;

    private static string? CheckName(string? name, int maxLength) =>
        name?.Trim().Length is >= 1 and var length && length <= maxLength
            ? null
            : $"name must have 1 to {maxLength} characters after trimming.";
}
