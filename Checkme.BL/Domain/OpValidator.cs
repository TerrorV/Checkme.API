namespace Checkme.BL.Domain;

/// <summary>
/// Shape checks from api-v2.md that make a batch malformed (HTTP 400): batch size, required
/// fields per op type, name length, quantity range and precision, unit requires quantity.
/// </summary>
public static class OpValidator
{
    public const int MinOpsPerBatch = 1;
    public const int MaxOpsPerBatch = 100;
    public const int MaxNameLength = 200;
    public const int MaxQuantityDecimals = 3;

    /// <summary>Returns one message per problem; empty when the batch is well formed.</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<Op> ops)
    {
        ArgumentNullException.ThrowIfNull(ops);
        var errors = new System.Collections.Generic.List<string>();
        if (ops.Count is < MinOpsPerBatch or > MaxOpsPerBatch)
        {
            errors.Add($"ops: a batch holds {MinOpsPerBatch} to {MaxOpsPerBatch} ops, got {ops.Count}.");
        }

        for (var i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            if (op is null)
            {
                errors.Add($"ops[{i}]: op is missing.");
                continue;
            }

            foreach (var error in ValidateOp(op))
            {
                errors.Add($"ops[{i}]: {error}");
            }
        }

        return errors;
    }

    private static IEnumerable<string> ValidateOp(Op op)
    {
        if (op.OpId == Guid.Empty)
        {
            yield return "opId is required.";
        }

        if (op.ItemId == Guid.Empty)
        {
            yield return "itemId is required.";
        }

        if (!Enum.IsDefined(op.Type))
        {
            yield return "type is unknown.";
            yield break;
        }

        if (op.Type is OpType.Add or OpType.Rename)
        {
            var name = op.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength)
            {
                yield return $"name must have 1 to {MaxNameLength} characters after trimming.";
            }
        }

        if (op.Type == OpType.SetState && (op.State is null || !Enum.IsDefined(op.State.Value)))
        {
            yield return "state is required.";
        }

        if (op.Type is OpType.Add or OpType.SetQuantity)
        {
            if (op.Quantity is { } quantity
                && (quantity <= 0 || decimal.Round(quantity, MaxQuantityDecimals) != quantity))
            {
                yield return $"quantity must be greater than 0 with at most {MaxQuantityDecimals} decimal places.";
            }

            if (op.Unit is { } unit)
            {
                if (!Enum.IsDefined(unit))
                {
                    yield return "unit is unknown.";
                }

                if (op.Quantity is null)
                {
                    yield return "unit requires quantity.";
                }
            }
        }
    }
}
