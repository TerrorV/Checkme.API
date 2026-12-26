namespace Checkme.BL.Domain;

/// <summary>
/// Applies a batch of ops to a list following api-v2.md rules 1-8, 11 and 12 and the item limit of rule 10. Pure code: no I/O, the clock
/// comes in as a parameter. The caller stores the result in one transaction and serialises writers
/// per list (rule 8: arrival order at the server decides, the later op wins per field).
/// </summary>
public static class ListOps
{
    /// <summary>Rule 10: live items per list. An add that would create one more is rejected (<see cref="OpReasons.ListFull"/>).</summary>
    public const int MaxLiveItems = 2000;

    /// <summary>
    /// Applies <paramref name="ops"/> to <paramref name="list"/> in order (rule 1) and mutates it.
    /// </summary>
    /// <param name="list">The list; its <see cref="List.AppliedOps"/> must hold every earlier result for the batch's opIds.</param>
    /// <param name="ops">The batch.</param>
    /// <param name="at">Server time stamped on changed items and changes.</param>
    /// <exception cref="ArgumentException">
    /// The batch is malformed (see <see cref="OpValidator"/>); nothing is applied.
    /// </exception>
    public static ApplyResult Apply(List list, IReadOnlyList<Op> ops, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(list);
        var errors = OpValidator.Validate(ops);
        if (errors.Count > 0)
        {
            throw new ArgumentException("Malformed batch: " + string.Join(" ", errors), nameof(ops));
        }

        var results = new System.Collections.Generic.List<OpResult>(ops.Count);
        var changes = new System.Collections.Generic.List<Change>();
        var recorded = new System.Collections.Generic.List<OpResult>(ops.Count);

        foreach (var op in ops)
        {
            // Rule 2: an opId is applied at most once per list; a repeat returns the stored result.
            if (list.AppliedOps.TryGetValue(op.OpId, out var stored))
            {
                results.Add(stored with { Status = OpStatus.Duplicate });
                continue;
            }

            var (result, change) = ApplyOne(list, op, at);
            if (change is { } c)
            {
                list.Version++;
                changes.Add(new Change(Change.IdFor(list.Id, list.Version), list.Version, c.Kind, c.Item, at));
            }

            list.RecordOp(result);
            results.Add(result);
            recorded.Add(result);
        }

        return new ApplyResult(list.Version, results, changes, recorded);
    }

    private readonly record struct PendingChange(ChangeKind Kind, Item Item);

    private static (OpResult Result, PendingChange? Change) ApplyOne(List list, Op op, DateTimeOffset at) =>
        op.Type switch
        {
            OpType.Add => Add(list, op, at),
            OpType.Rename => Rename(list, op, at),
            OpType.SetState => SetState(list, op, at),
            OpType.SetQuantity => SetQuantity(list, op, at),
            OpType.SetBarcode => SetBarcode(list, op, at),
            OpType.SetPicture => SetPicture(list, op, at),
            OpType.Remove => Remove(list, op, at),
            _ => throw new ArgumentOutOfRangeException(nameof(op), op.Type, "Unknown op type."),
        };

    private static (OpResult, PendingChange?) Add(List list, Op op, DateTimeOffset at)
    {
        // Rule 3: an existing itemId, even removed, is a duplicate add.
        if (list.Find(op.ItemId) is not null)
        {
            return (new OpResult(op.OpId, OpStatus.Duplicate, op.ItemId), null);
        }

        var name = op.Name!.Trim();

        // Rule 4: same name as a live item merges into it.
        if (list.FindLiveByName(name) is { } existing)
        {
            var merged = existing;
            if (merged.State == ItemState.Done)
            {
                merged = merged with { State = ItemState.Outstanding };
            }

            if (op.Quantity is not null && (merged.Quantity != op.Quantity || merged.Unit != op.Unit))
            {
                merged = merged with { Quantity = op.Quantity, Unit = op.Unit };
            }

            if (op.Barcode is not null)
            {
                merged = merged with { Barcode = op.Barcode };
            }

            var result = new OpResult(op.OpId, OpStatus.Merged, existing.Id);
            if (merged == existing)
            {
                return (result, null);
            }

            // One op records one change (rule 1). Reactivation wins the kind; the snapshot carries
            // any quantity or barcode replacement too.
            var kind = merged.State != existing.State ? ChangeKind.StateChanged : ChangeKind.QuantityChanged;
            merged = merged with { UpdatedAt = at };
            list.Replace(merged);
            return (result, new PendingChange(kind, merged));
        }

        // Rule 10: only a new item counts against the limit; a merge (above) is still allowed on a full list.
        if (list.LiveCount >= MaxLiveItems)
        {
            return (new OpResult(op.OpId, OpStatus.Rejected, op.ItemId, OpReasons.ListFull), null);
        }

        var item = new Item(op.ItemId, name, ItemState.Outstanding, op.Quantity, op.Unit, at, Barcode: op.Barcode);
        list.Add(item);
        return (new OpResult(op.OpId, OpStatus.Applied, item.Id), new PendingChange(ChangeKind.Added, item));
    }

    private static (OpResult, PendingChange?) Rename(List list, Op op, DateTimeOffset at)
    {
        if (FindLive(list, op) is not { } item)
        {
            return (NotFound(op), null);
        }

        var name = op.Name!.Trim();

        // Rule 5: another live item already has this name.
        if (list.FindLiveByName(name, except: item.Id) is not null)
        {
            return (new OpResult(op.OpId, OpStatus.Rejected, item.Id, OpReasons.NameTaken), null);
        }

        return string.Equals(item.Name, name, StringComparison.Ordinal)
            ? Noop(op)
            : Applied(list, op, item with { Name = name, UpdatedAt = at }, ChangeKind.Renamed);
    }

    private static (OpResult, PendingChange?) SetState(List list, Op op, DateTimeOffset at)
    {
        if (FindLive(list, op) is not { } item)
        {
            return (NotFound(op), null);
        }

        var state = op.State!.Value;
        return item.State == state
            ? Noop(op)
            : Applied(list, op, item with { State = state, UpdatedAt = at }, ChangeKind.StateChanged);
    }

    private static (OpResult, PendingChange?) SetQuantity(List list, Op op, DateTimeOffset at)
    {
        if (FindLive(list, op) is not { } item)
        {
            return (NotFound(op), null);
        }

        // Both absent clears the amount.
        return item.Quantity == op.Quantity && item.Unit == op.Unit
            ? Noop(op)
            : Applied(list, op, item with { Quantity = op.Quantity, Unit = op.Unit, UpdatedAt = at }, ChangeKind.QuantityChanged);
    }

    private static (OpResult, PendingChange?) SetBarcode(List list, Op op, DateTimeOffset at)
    {
        if (FindLive(list, op) is not { } item)
        {
            return (NotFound(op), null);
        }

        // Absent clears the barcode.
        return string.Equals(item.Barcode, op.Barcode, StringComparison.Ordinal)
            ? Noop(op)
            : Applied(list, op, item with { Barcode = op.Barcode, UpdatedAt = at }, ChangeKind.QuantityChanged);
    }

    private static (OpResult, PendingChange?) SetPicture(List list, Op op, DateTimeOffset at)
    {
        if (FindLive(list, op) is not { } item)
        {
            return (NotFound(op), null);
        }

        // Absent clears the picture.
        if (item.Picture == op.Picture)
        {
            return Noop(op);
        }

        // Rule 11: the bytes come first.
        return op.Picture is { } picture && !list.Pictures.Contains(picture)
            ? (new OpResult(op.OpId, OpStatus.Rejected, item.Id, OpReasons.PictureNotFound), null)
            : Applied(list, op, item with { Picture = op.Picture, UpdatedAt = at }, ChangeKind.QuantityChanged);
    }

    private static (OpResult, PendingChange?) Remove(List list, Op op, DateTimeOffset at)
    {
        if (FindLive(list, op) is not { } item)
        {
            return (NotFound(op), null);
        }

        // Rule 12: its picture goes with it.
        return Applied(list, op, item with { Removed = true, Picture = null, UpdatedAt = at }, ChangeKind.Removed);
    }

    /// <summary>Rule 6: unknown and removed items are both "not found".</summary>
    private static Item? FindLive(List list, Op op) => list.Find(op.ItemId) is { Removed: false } item ? item : null;

    private static (OpResult, PendingChange?) Applied(List list, Op op, Item updated, ChangeKind kind)
    {
        list.Replace(updated);
        return (new OpResult(op.OpId, OpStatus.Applied, updated.Id), new PendingChange(kind, updated));
    }

    /// <summary>Rule 7: nothing would change, so no version bump and no change entry.</summary>
    private static (OpResult, PendingChange?) Noop(Op op) => (new OpResult(op.OpId, OpStatus.Noop, op.ItemId), null);

    private static OpResult NotFound(Op op) => new(op.OpId, OpStatus.Rejected, op.ItemId, OpReasons.NotFound);
}
