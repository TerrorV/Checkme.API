using Checkme.BL.Domain;

namespace Checkme.DAL.Sqlite.Rows;

/// <summary>Table <c>stores</c>: one row per store.</summary>
public sealed class StoreRow
{
    public Guid Id { get; set; }

    /// <summary>Concurrency token: a write that read an older version fails instead of overwriting.</summary>
    public int Version { get; set; }

    public string Name { get; set; } = "";

    /// <summary>Size of the map's grid; both null when the store has no map.</summary>
    public int? MapColumns { get; set; }

    public int? MapRows { get; set; }

    /// <summary>Cell of the entrance on the map; both null when it is not marked.</summary>
    public int? EntranceX { get; set; }

    public int? EntranceY { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Table <c>store_sections</c>: every section of a store, removed ones included (rule 3: removal is final).</summary>
public sealed class SectionRow
{
    public Guid StoreId { get; set; }

    public Guid Id { get; set; }

    /// <summary>Walking order within the store. Without meaning for a removed section.</summary>
    public int Position { get; set; }

    public string Name { get; set; } = "";

    /// <summary>The section's box on the map; all four null when it is not drawn, and for a removed section.</summary>
    public int? BoxX { get; set; }

    public int? BoxY { get; set; }

    public int? BoxWidth { get; set; }

    public int? BoxHeight { get; set; }

    /// <summary>Number of the section's aisle; null when it has none, and for a removed section.</summary>
    public int? Aisle { get; set; }

    public bool Removed { get; set; }
}

/// <summary>Table <c>store_placements</c>: which section holds a product. Unplaced products have no row.</summary>
public sealed class PlacementRow
{
    public Guid StoreId { get; set; }

    /// <summary>
    /// Part of the key, compared by its exact characters: SQLite ignores case for ASCII only, so uniqueness ignoring
    /// case (rule 2) is up to the domain.
    /// </summary>
    public string Name { get; set; } = "";

    public string? Barcode { get; set; }

    public Guid SectionId { get; set; }
}

/// <summary>Table <c>store_applied_ops</c>: the stored result of every op applied to a store (rule 1).</summary>
public sealed class StoreAppliedOpRow
{
    public Guid StoreId { get; set; }

    public Guid OpId { get; set; }

    public StoreOpStatus Status { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset AppliedAt { get; set; }
}
