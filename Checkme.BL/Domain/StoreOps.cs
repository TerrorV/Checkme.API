namespace Checkme.BL.Domain;

/// <summary>
/// Applies a batch of ops to a store following stores-v2.md rules 1-5 and 7-9. Pure code: no I/O. The caller stores the
/// result in one transaction and serialises writers per store.
/// </summary>
public static class StoreOps
{
    /// <summary>Rule 8: sections per store; removed ones do not count.</summary>
    public const int MaxSections = 100;

    /// <summary>Rule 8: placements per store.</summary>
    public const int MaxPlacements = 2000;

    /// <summary>Applies <paramref name="ops"/> to <paramref name="store"/> in order (rule 1) and mutates it.</summary>
    /// <param name="store">The store; its <see cref="Store.AppliedOps"/> must hold every earlier result for the batch's opIds.</param>
    /// <param name="ops">The batch.</param>
    /// <exception cref="ArgumentException">
    /// The batch is malformed (see <see cref="StoreOpValidator"/>); nothing is applied.
    /// </exception>
    public static StoreApplyResult Apply(Store store, IReadOnlyList<StoreOp> ops)
    {
        ArgumentNullException.ThrowIfNull(store);
        var errors = StoreOpValidator.Validate(ops);
        if (errors.Count > 0)
        {
            throw new ArgumentException("Malformed batch: " + string.Join(" ", errors), nameof(ops));
        }

        var results = new List<StoreOpResult>(ops.Count);
        var recorded = new List<StoreOpResult>(ops.Count);
        foreach (var op in ops)
        {
            // Rule 1: an opId is applied at most once per store; a repeat returns the stored result.
            if (store.AppliedOps.TryGetValue(op.OpId, out var stored))
            {
                results.Add(stored with { Status = StoreOpStatus.Duplicate });
                continue;
            }

            var outcome = ApplyOne(store, op);
            if (outcome.Status == StoreOpStatus.Applied)
            {
                store.Version++;
            }

            var result = new StoreOpResult(op.OpId, outcome.Status, outcome.Reason);
            store.RecordOp(result);
            results.Add(result);
            recorded.Add(result);
        }

        return new StoreApplyResult(store.Version, results, recorded);
    }

    /// <summary>What an op did. <see cref="Applied"/> always means that the store changed.</summary>
    private readonly record struct Outcome(StoreOpStatus Status, string? Reason = null)
    {
        public static readonly Outcome Applied = new(StoreOpStatus.Applied);
        public static readonly Outcome Duplicate = new(StoreOpStatus.Duplicate);
        public static readonly Outcome Noop = new(StoreOpStatus.Noop);
        public static readonly Outcome NameTaken = new(StoreOpStatus.Rejected, StoreOpReasons.NameTaken);
        public static readonly Outcome NotFound = new(StoreOpStatus.Rejected, StoreOpReasons.NotFound);
        public static readonly Outcome StoreFull = new(StoreOpStatus.Rejected, StoreOpReasons.StoreFull);
        public static readonly Outcome NoMap = new(StoreOpStatus.Rejected, StoreOpReasons.NoMap);
        public static readonly Outcome OutOfBounds = new(StoreOpStatus.Rejected, StoreOpReasons.OutOfBounds);
    }

    // The validator has made sure that the fields an op type needs are there.
    private static Outcome ApplyOne(Store store, StoreOp op) =>
        op.Type switch
        {
            StoreOpType.RenameStore => RenameStore(store, op.Name!.Trim()),
            StoreOpType.AddSection => AddSection(store, op.SectionId!.Value, op.Name!.Trim(), op.BeforeSectionId),
            StoreOpType.RenameSection => RenameSection(store, op.SectionId!.Value, op.Name!.Trim()),
            StoreOpType.MoveSection => MoveSection(store, op.SectionId!.Value, op.BeforeSectionId),
            StoreOpType.RemoveSection => RemoveSection(store, op.SectionId!.Value),
            StoreOpType.Place => Place(store, op.Name!.Trim(), op.Barcode, op.SectionId!.Value),
            StoreOpType.Unplace => store.Unplace(op.Name!.Trim()) ? Outcome.Applied : Outcome.Noop,
            StoreOpType.SetMap => SetMap(store, op.Map),
            StoreOpType.SetBox => SetBox(store, op.SectionId!.Value, op.Box),
            StoreOpType.SetAisle => SetAisle(store, op.SectionId!.Value, op.Aisle),
            _ => throw new ArgumentOutOfRangeException(nameof(op), op.Type, "Unknown op type."),
        };

    private static Outcome RenameStore(Store store, string name)
    {
        if (store.Name == name)
        {
            return Outcome.Noop;
        }

        store.Name = name;
        return Outcome.Applied;
    }

    private static Outcome AddSection(Store store, Guid sectionId, string name, Guid? beforeSectionId)
    {
        // Rule 3: a sectionId that exists or existed is a duplicate add.
        if (store.IndexOfSection(sectionId) >= 0 || store.RemovedSectionIds.Contains(sectionId))
        {
            return Outcome.Duplicate;
        }

        var index = beforeSectionId is { } before ? store.IndexOfSection(before) : store.Sections.Count;
        if (index < 0)
        {
            return Outcome.NotFound;
        }

        if (store.IsSectionNameTaken(name, except: sectionId))
        {
            return Outcome.NameTaken;
        }

        if (store.Sections.Count >= MaxSections)
        {
            return Outcome.StoreFull;
        }

        store.InsertSection(index, new Section(sectionId, name));
        return Outcome.Applied;
    }

    private static Outcome RenameSection(Store store, Guid sectionId, string name)
    {
        var index = store.IndexOfSection(sectionId);
        if (index < 0)
        {
            return Outcome.NotFound;
        }

        if (store.IsSectionNameTaken(name, except: sectionId))
        {
            return Outcome.NameTaken;
        }

        var section = store.Sections[index];
        if (section.Name == name)
        {
            return Outcome.Noop;
        }

        store.ReplaceSection(index, section with { Name = name });
        return Outcome.Applied;
    }

    private static Outcome MoveSection(Store store, Guid sectionId, Guid? beforeSectionId)
    {
        var from = store.IndexOfSection(sectionId);
        var before = beforeSectionId is { } id ? store.IndexOfSection(id) : store.Sections.Count;
        if (from < 0 || before < 0)
        {
            return Outcome.NotFound;
        }

        // Taking the section out shifts everything behind it one place forward.
        var to = before > from ? before - 1 : before;
        if (to == from)
        {
            return Outcome.Noop;
        }

        store.MoveSection(from, to);
        return Outcome.Applied;
    }

    private static Outcome RemoveSection(Store store, Guid sectionId)
    {
        var index = store.IndexOfSection(sectionId);
        if (index < 0)
        {
            return Outcome.NotFound;
        }

        store.RemoveSection(index);
        return Outcome.Applied;
    }

    private static Outcome Place(Store store, string name, string? barcode, Guid sectionId)
    {
        if (store.IndexOfSection(sectionId) < 0)
        {
            return Outcome.NotFound;
        }

        var existing = store.FindPlacement(name);
        if (existing is null && store.Placements.Count >= MaxPlacements)
        {
            return Outcome.StoreFull;
        }

        // Rule 4: an absent barcode keeps the one the placement has.
        var placement = new Placement(name, barcode ?? existing?.Barcode, sectionId);
        if (placement == existing)
        {
            return Outcome.Noop;
        }

        store.Place(placement);
        return Outcome.Applied;
    }

    private static Outcome SetMap(Store store, StoreMap? map)
    {
        // Rule 7: the entrance and every box already drawn must be on the new map.
        if (map is not null
            && ((map.Entrance is { } entrance && !map.Contains(entrance))
                || store.Sections.Any(s => s.Box is { } box && !map.Contains(box))))
        {
            return Outcome.OutOfBounds;
        }

        if (store.Map == map)
        {
            return Outcome.Noop;
        }

        store.SetMap(map);
        return Outcome.Applied;
    }

    private static Outcome SetBox(Store store, Guid sectionId, Box? box)
    {
        var index = store.IndexOfSection(sectionId);
        if (index < 0)
        {
            return Outcome.NotFound;
        }

        if (box is not null)
        {
            if (store.Map is not { } map)
            {
                return Outcome.NoMap;
            }

            if (!map.Contains(box))
            {
                return Outcome.OutOfBounds;
            }
        }

        var section = store.Sections[index];
        if (section.Box == box)
        {
            return Outcome.Noop;
        }

        store.ReplaceSection(index, section with { Box = box });
        return Outcome.Applied;
    }

    private static Outcome SetAisle(Store store, Guid sectionId, int? aisle)
    {
        var index = store.IndexOfSection(sectionId);
        if (index < 0)
        {
            return Outcome.NotFound;
        }

        var section = store.Sections[index];
        if (section.Aisle == aisle)
        {
            return Outcome.Noop;
        }

        store.ReplaceSection(index, section with { Aisle = aisle });
        return Outcome.Applied;
    }
}
