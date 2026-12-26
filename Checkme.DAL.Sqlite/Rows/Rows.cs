using Checkme.BL.Domain;

namespace Checkme.DAL.Sqlite.Rows;

/// <summary>Table <c>lists</c>: one row per list.</summary>
public sealed class ListRow
{
    public Guid Id { get; set; }

    /// <summary>Concurrency token: a write that read an older version fails instead of overwriting.</summary>
    public int Version { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Table <c>items</c>: every item of a list, removed ones included (rule 6: removal is final).</summary>
public sealed class ItemRow
{
    public Guid ListId { get; set; }

    public Guid Id { get; set; }

    /// <summary>Display order within the list (insertion order).</summary>
    public int Position { get; set; }

    public string Name { get; set; } = "";

    public ItemState State { get; set; }

    public decimal? Quantity { get; set; }

    public Unit? Unit { get; set; }

    public string? Barcode { get; set; }

    public Guid? Picture { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public bool Removed { get; set; }
}

/// <summary>Table <c>changes</c>: the change log, one row per version, with the item as it was after the change.</summary>
public sealed class ChangeRow
{
    public Guid ListId { get; set; }

    public int Version { get; set; }

    public ChangeKind Kind { get; set; }

    public DateTimeOffset At { get; set; }

    public Guid ItemId { get; set; }

    public string ItemName { get; set; } = "";

    public ItemState ItemState { get; set; }

    public decimal? ItemQuantity { get; set; }

    public Unit? ItemUnit { get; set; }

    public string? ItemBarcode { get; set; }

    public Guid? ItemPicture { get; set; }

    public DateTimeOffset ItemUpdatedAt { get; set; }

    public bool ItemRemoved { get; set; }
}

/// <summary>Table <c>applied_ops</c>: the stored result of every op applied to a list (rule 2).</summary>
public sealed class AppliedOpRow
{
    public Guid ListId { get; set; }

    public Guid OpId { get; set; }

    public OpStatus Status { get; set; }

    public Guid ItemId { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset AppliedAt { get; set; }
}

/// <summary>Table <c>pictures</c>: what is known of each picture; its bytes are in <see cref="PictureFiles"/>.</summary>
public sealed class PictureRow
{
    public Guid ListId { get; set; }

    public Guid Id { get; set; }

    /// <summary>Name of the file that holds it.</summary>
    public Guid File { get; set; }

    public PictureType Type { get; set; }

    /// <summary>Length in bytes.</summary>
    public long Size { get; set; }

    /// <summary>Null while an item uses the picture, else when it is to be deleted (rule 12).</summary>
    public DateTimeOffset? DeleteAfter { get; set; }
}
