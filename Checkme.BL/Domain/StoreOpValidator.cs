namespace Checkme.BL.Domain;

/// <summary>
/// Shape checks from stores-v2.md that make a request malformed (HTTP 400): batch size, required fields per op type,
/// name length, barcode format.
/// </summary>
public static class StoreOpValidator
{
    public const int MaxStoreNameLength = 100;
    public const int MaxSectionNameLength = 60;
    public const int MaxPlacementNameLength = OpValidator.MaxNameLength;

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

        if (op.Type is not (StoreOpType.RenameStore or StoreOpType.Unplace)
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
    }

    private static string? CheckName(string? name, int maxLength) =>
        name?.Trim().Length is >= 1 and var length && length <= maxLength
            ? null
            : $"name must have 1 to {maxLength} characters after trimming.";
}
