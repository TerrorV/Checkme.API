using Checkme.DAL.Sqlite.Rows;
using Microsoft.EntityFrameworkCore;

namespace Checkme.DAL.Sqlite;

/// <summary>
/// EF Core context for the Checkme SQLite database: tables <c>lists</c>, <c>items</c>, <c>changes</c>,
/// <c>applied_ops</c> and <c>pictures</c> for lists; <c>stores</c>, <c>store_sections</c>, <c>store_placements</c> and
/// <c>store_applied_ops</c> for stores. The schema is created and upgraded by migrations at startup
/// (<see cref="ServiceCollectionExtensions.MigrateCheckmeDatabaseAsync"/>).
/// </summary>
public sealed class CheckmeDbContext(DbContextOptions<CheckmeDbContext> options) : DbContext(options)
{
    public DbSet<ListRow> Lists => Set<ListRow>();

    public DbSet<ItemRow> Items => Set<ItemRow>();

    public DbSet<ChangeRow> Changes => Set<ChangeRow>();

    public DbSet<AppliedOpRow> AppliedOps => Set<AppliedOpRow>();

    public DbSet<PictureRow> Pictures => Set<PictureRow>();

    public DbSet<StoreRow> Stores => Set<StoreRow>();

    public DbSet<SectionRow> Sections => Set<SectionRow>();

    public DbSet<PlacementRow> Placements => Set<PlacementRow>();

    public DbSet<StoreAppliedOpRow> StoreAppliedOps => Set<StoreAppliedOpRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ListRow>(e =>
        {
            e.ToTable("lists");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id");
            e.Property(r => r.Version).HasColumnName("version").IsConcurrencyToken();
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<ItemRow>(e =>
        {
            e.ToTable("items");
            e.HasKey(r => new { r.ListId, r.Id });
            e.HasOne<ListRow>().WithMany().HasForeignKey(r => r.ListId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.ListId).HasColumnName("list_id");
            e.Property(r => r.Id).HasColumnName("id");
            e.Property(r => r.Position).HasColumnName("position");
            e.Property(r => r.Name).HasColumnName("name").HasMaxLength(200);
            e.Property(r => r.State).HasColumnName("state").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.Quantity).HasColumnName("quantity");
            e.Property(r => r.Unit).HasColumnName("unit").HasConversion<string>().HasMaxLength(8);
            e.Property(r => r.Barcode).HasColumnName("barcode").HasMaxLength(14);
            e.Property(r => r.Picture).HasColumnName("picture");
            e.Property(r => r.UpdatedAt).HasColumnName("updated_at");
            e.Property(r => r.Removed).HasColumnName("removed");
            e.HasIndex(r => new { r.ListId, r.Position }).IsUnique();
        });

        modelBuilder.Entity<ChangeRow>(e =>
        {
            e.ToTable("changes");
            e.HasKey(r => new { r.ListId, r.Version });
            e.HasOne<ListRow>().WithMany().HasForeignKey(r => r.ListId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.ListId).HasColumnName("list_id");
            e.Property(r => r.Version).HasColumnName("version");
            e.Property(r => r.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.At).HasColumnName("at");
            e.Property(r => r.ItemId).HasColumnName("item_id");
            e.Property(r => r.ItemName).HasColumnName("item_name").HasMaxLength(200);
            e.Property(r => r.ItemState).HasColumnName("item_state").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.ItemQuantity).HasColumnName("item_quantity");
            e.Property(r => r.ItemUnit).HasColumnName("item_unit").HasConversion<string>().HasMaxLength(8);
            e.Property(r => r.ItemBarcode).HasColumnName("item_barcode").HasMaxLength(14);
            e.Property(r => r.ItemPicture).HasColumnName("item_picture");
            e.Property(r => r.ItemUpdatedAt).HasColumnName("item_updated_at");
            e.Property(r => r.ItemRemoved).HasColumnName("item_removed");
        });

        modelBuilder.Entity<AppliedOpRow>(e =>
        {
            e.ToTable("applied_ops");
            e.HasKey(r => new { r.ListId, r.OpId });
            e.HasOne<ListRow>().WithMany().HasForeignKey(r => r.ListId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.ListId).HasColumnName("list_id");
            e.Property(r => r.OpId).HasColumnName("op_id");
            e.Property(r => r.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.ItemId).HasColumnName("item_id");
            e.Property(r => r.Reason).HasColumnName("reason").HasMaxLength(64);
            e.Property(r => r.AppliedAt).HasColumnName("applied_at");
        });

        modelBuilder.Entity<PictureRow>(e =>
        {
            e.ToTable("pictures");
            e.HasKey(r => new { r.ListId, r.Id });
            e.HasOne<ListRow>().WithMany().HasForeignKey(r => r.ListId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.ListId).HasColumnName("list_id");
            e.Property(r => r.Id).HasColumnName("id");
            e.Property(r => r.File).HasColumnName("file");
            e.Property(r => r.Type).HasColumnName("type").HasConversion<string>().HasMaxLength(8);
            e.Property(r => r.Size).HasColumnName("size");
            e.Property(r => r.DeleteAfter).HasColumnName("delete_after");
        });

        modelBuilder.Entity<StoreRow>(e =>
        {
            e.ToTable("stores");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id");
            e.Property(r => r.Version).HasColumnName("version").IsConcurrencyToken();
            e.Property(r => r.Name).HasColumnName("name").HasMaxLength(100);
            e.Property(r => r.MapColumns).HasColumnName("map_columns");
            e.Property(r => r.MapRows).HasColumnName("map_rows");
            e.Property(r => r.EntranceX).HasColumnName("entrance_x");
            e.Property(r => r.EntranceY).HasColumnName("entrance_y");
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
        });

        // No unique index on the position, nor on a placement's barcode: a batch may swap two of them, and SQLite
        // checks uniqueness row by row. The domain keeps both unique.
        modelBuilder.Entity<SectionRow>(e =>
        {
            e.ToTable("store_sections");
            e.HasKey(r => new { r.StoreId, r.Id });
            e.HasOne<StoreRow>().WithMany().HasForeignKey(r => r.StoreId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.StoreId).HasColumnName("store_id");
            e.Property(r => r.Id).HasColumnName("id");
            e.Property(r => r.Position).HasColumnName("position");
            e.Property(r => r.Name).HasColumnName("name").HasMaxLength(60);
            e.Property(r => r.BoxX).HasColumnName("box_x");
            e.Property(r => r.BoxY).HasColumnName("box_y");
            e.Property(r => r.BoxWidth).HasColumnName("box_width");
            e.Property(r => r.BoxHeight).HasColumnName("box_height");
            e.Property(r => r.Aisle).HasColumnName("aisle");
            e.Property(r => r.Removed).HasColumnName("removed");
        });

        modelBuilder.Entity<PlacementRow>(e =>
        {
            e.ToTable("store_placements");
            e.HasKey(r => new { r.StoreId, r.Name });
            e.HasOne<SectionRow>().WithMany().HasForeignKey(r => new { r.StoreId, r.SectionId }).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.StoreId).HasColumnName("store_id");
            e.Property(r => r.Name).HasColumnName("name").HasMaxLength(200);
            e.Property(r => r.Barcode).HasColumnName("barcode").HasMaxLength(14);
            e.Property(r => r.SectionId).HasColumnName("section_id");
        });

        modelBuilder.Entity<StoreAppliedOpRow>(e =>
        {
            e.ToTable("store_applied_ops");
            e.HasKey(r => new { r.StoreId, r.OpId });
            e.HasOne<StoreRow>().WithMany().HasForeignKey(r => r.StoreId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.StoreId).HasColumnName("store_id");
            e.Property(r => r.OpId).HasColumnName("op_id");
            e.Property(r => r.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.Reason).HasColumnName("reason").HasMaxLength(64);
            e.Property(r => r.AppliedAt).HasColumnName("applied_at");
        });
    }
}
