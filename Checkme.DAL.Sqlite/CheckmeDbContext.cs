using Checkme.DAL.Sqlite.Rows;
using Microsoft.EntityFrameworkCore;

namespace Checkme.DAL.Sqlite;

/// <summary>
/// EF Core context for the Checkme SQLite database: tables <c>lists</c>, <c>items</c>, <c>changes</c>
/// and <c>applied_ops</c>. The schema is created and upgraded by migrations at startup
/// (<see cref="ServiceCollectionExtensions.MigrateCheckmeDatabaseAsync"/>).
/// </summary>
public sealed class CheckmeDbContext(DbContextOptions<CheckmeDbContext> options) : DbContext(options)
{
    public DbSet<ListRow> Lists => Set<ListRow>();

    public DbSet<ItemRow> Items => Set<ItemRow>();

    public DbSet<ChangeRow> Changes => Set<ChangeRow>();

    public DbSet<AppliedOpRow> AppliedOps => Set<AppliedOpRow>();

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
    }
}
