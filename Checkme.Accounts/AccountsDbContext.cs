using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Checkme.Accounts;

/// <summary>Table <c>accounts</c>: one person, known by provider and the provider's subject. Nothing else is kept.</summary>
public sealed class AccountRow
{
    public Guid Id { get; set; }

    /// <summary>The issuer of an OpenID Connect provider, else <c>facebook</c> or <c>test</c>.</summary>
    public string Provider { get; set; } = "";

    public string Subject { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Table <c>sessions</c>: the token itself is only in the browser's cookie.</summary>
public sealed class SessionRow
{
    public Guid Id { get; set; }

    /// <summary>SHA-256 of the token, in hex.</summary>
    public string TokenHash { get; set; } = "";

    public Guid AccountId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>Table <c>parties</c>.</summary>
public sealed class PartyRow
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public PartyKind Kind { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The plan the operator chose; null while the party has <see cref="DefaultPlan"/>.</summary>
    public PartyPlan? Plan { get; set; }
}

/// <summary>Table <c>members</c>: who belongs to which party.</summary>
public sealed class MemberRow
{
    public Guid PartyId { get; set; }

    public Guid AccountId { get; set; }

    public PartyRole Role { get; set; }

    public DateTimeOffset JoinedAt { get; set; }
}

/// <summary>Table <c>invitations</c>: a used-up one stays until it expires, a withdrawn one is deleted.</summary>
public sealed class InvitationRow
{
    public Guid Id { get; set; }

    public Guid PartyId { get; set; }

    public Guid InvitedBy { get; set; }

    /// <summary>What someone who accepts it becomes; never an owner.</summary>
    public PartyRole Role { get; set; }

    /// <summary>SHA-256 of the token, in hex.</summary>
    public string TokenHash { get; set; } = "";

    public DateTimeOffset ExpiresAt { get; set; }

    public int UsesLeft { get; set; }
}

/// <summary>
/// Table <c>documents</c>: a list or store of Checkme.API and the party it belongs to. Rows are never deleted: an id
/// without a row counts as made before accounts, and is open to anyone who has it.
/// </summary>
public sealed class DocumentRow
{
    public Guid Id { get; set; }

    /// <summary>Not a foreign key: an ended document outlives its party.</summary>
    public Guid PartyId { get; set; }

    public DocumentKind Kind { get; set; }

    public string Name { get; set; } = "";

    public DocumentAccess Access { get; set; }

    public bool FeedsInventory { get; set; }

    public bool Ended { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Table <c>deleted_parties</c>: rows are never deleted, so that the id of a deleted party is never given to another
/// one, which would inherit its documents and whatever InventoryService still has of it.
/// </summary>
public sealed class DeletedPartyRow
{
    public Guid Id { get; set; }

    public DateTimeOffset DeletedAt { get; set; }

    /// <summary>InventoryService has confirmed that the party's stock is gone.</summary>
    public bool InventoryDeleted { get; set; }

    /// <summary>Checkme.API has confirmed that the contents of the party's documents are gone.</summary>
    public bool ContentsDeleted { get; set; }
}

/// <summary>
/// Table <c>free_photos</c>: the party that has a person's free photos of a month (<see cref="FreePhotoStore"/>). Not tied to
/// the account or the party, because it has to outlive both; rows of earlier months are deleted.
/// </summary>
public sealed class FreePhotosRow
{
    /// <summary>A hash of provider and subject, see <see cref="PersonKey"/>.</summary>
    public string Person { get; set; } = "";

    /// <summary>Months since the year 0.</summary>
    public int Month { get; set; }

    public Guid PartyId { get; set; }
}

/// <summary>
/// Table <c>new_parties</c>: who made a party in the last 24 hours, for <see cref="AccountLimits.NewPartiesPerDay"/>. Outlives the
/// party and the account like <see cref="FreePhotosRow"/>; older rows are deleted.
/// </summary>
public sealed class NewPartyRow
{
    public Guid PartyId { get; set; }

    /// <summary>A hash of provider and subject, see <see cref="PersonKey"/>.</summary>
    public string Person { get; set; } = "";

    public DateTimeOffset MadeAt { get; set; }
}

/// <summary>
/// Table <c>exports</c>: the export of a party (<see cref="ExportStore"/>), one at most. It goes with the party; its file is
/// deleted when there is no row for it.
/// </summary>
public sealed class ExportRow
{
    public Guid Id { get; set; }

    public Guid PartyId { get; set; }

    public ExportStatus Status { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    /// <summary>Null while it is being made, like <see cref="ExpiresAt"/>.</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>The size of the file, when there is one.</summary>
    public long? Bytes { get; set; }
}

/// <summary>
/// Table <c>traces</c>: a deletion after which the database's files may still have names that no row has any more
/// (<see cref="TraceStore"/>). Written in the transaction of the deletion, so that none is forgotten when the gateway stops.
/// </summary>
public sealed class TraceRow
{
    /// <summary>Counts up and is never used again.</summary>
    public long Id { get; set; }
}

/// <summary>EF Core context for the accounts database, a SQLite file of its own (accounts-v1.md rule 6).</summary>
public sealed class AccountsDbContext(DbContextOptions<AccountsDbContext> options) : DbContext(options)
{
    public DbSet<AccountRow> Accounts => Set<AccountRow>();

    public DbSet<SessionRow> Sessions => Set<SessionRow>();

    public DbSet<PartyRow> Parties => Set<PartyRow>();

    public DbSet<MemberRow> Members => Set<MemberRow>();

    public DbSet<InvitationRow> Invitations => Set<InvitationRow>();

    public DbSet<DocumentRow> Documents => Set<DocumentRow>();

    public DbSet<DeletedPartyRow> DeletedParties => Set<DeletedPartyRow>();

    public DbSet<FreePhotosRow> FreePhotos => Set<FreePhotosRow>();

    public DbSet<NewPartyRow> NewParties => Set<NewPartyRow>();

    public DbSet<ExportRow> Exports => Set<ExportRow>();

    public DbSet<TraceRow> Traces => Set<TraceRow>();

    /// <summary>Null when there is no such party or the account does not belong to it.</summary>
    internal async Task<PartyRole?> RoleAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken) =>
        await Members
            .Where(m => m.PartyId == partyId && m.AccountId == accountId)
            .Select(m => (PartyRole?)m.Role)
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>May this account do an owner's work in the party?</summary>
    internal async Task<PartyAccess> OwnerAccessAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken) =>
        await RoleAsync(accountId, partyId, cancellationToken) switch
        {
            PartyRole.Owner => PartyAccess.Allowed,
            null => PartyAccess.NotFound,
            _ => PartyAccess.OwnerOnly,
        };

    internal async Task<bool> IsBusinessAsync(Guid partyId, CancellationToken cancellationToken) =>
        await Parties.AnyAsync(p => p.Id == partyId && p.Kind == PartyKind.Business, cancellationToken);

    /// <summary>Times are stored as Unix milliseconds, so SQLite can compare and sort them.</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UnixMilliseconds>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AccountRow>(e =>
        {
            e.ToTable("accounts");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(r => r.Provider).HasColumnName("provider");
            e.Property(r => r.Subject).HasColumnName("subject");
            e.Property(r => r.DisplayName).HasColumnName("display_name").HasMaxLength(AccountNames.MaxLength);
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
            e.HasIndex(r => new { r.Provider, r.Subject }).IsUnique();
        });

        modelBuilder.Entity<SessionRow>(e =>
        {
            e.ToTable("sessions");
            e.HasKey(r => r.Id);
            e.HasOne<AccountRow>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(r => r.TokenHash).HasColumnName("token_hash").HasMaxLength(64);
            e.Property(r => r.AccountId).HasColumnName("account_id");
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
            e.Property(r => r.ExpiresAt).HasColumnName("expires_at");
            e.HasIndex(r => r.TokenHash).IsUnique();
            e.HasIndex(r => r.ExpiresAt);
        });

        modelBuilder.Entity<PartyRow>(e =>
        {
            e.ToTable("parties");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(r => r.Name).HasColumnName("name").HasMaxLength(AccountNames.MaxLength);
            e.Property(r => r.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
            e.Property(r => r.Plan).HasColumnName("plan").HasConversion<string>().HasMaxLength(16);
        });

        modelBuilder.Entity<MemberRow>(e =>
        {
            e.ToTable("members");
            e.HasKey(r => new { r.PartyId, r.AccountId });
            e.HasOne<PartyRow>().WithMany().HasForeignKey(r => r.PartyId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AccountRow>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.PartyId).HasColumnName("party_id");
            e.Property(r => r.AccountId).HasColumnName("account_id");
            e.Property(r => r.Role).HasColumnName("role").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.JoinedAt).HasColumnName("joined_at");
        });

        modelBuilder.Entity<InvitationRow>(e =>
        {
            e.ToTable("invitations");
            e.HasKey(r => r.Id);
            e.HasOne<PartyRow>().WithMany().HasForeignKey(r => r.PartyId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AccountRow>().WithMany().HasForeignKey(r => r.InvitedBy).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(r => r.PartyId).HasColumnName("party_id");
            e.Property(r => r.InvitedBy).HasColumnName("invited_by");
            e.Property(r => r.Role).HasColumnName("role").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.TokenHash).HasColumnName("token_hash").HasMaxLength(64);
            e.Property(r => r.ExpiresAt).HasColumnName("expires_at");
            e.Property(r => r.UsesLeft).HasColumnName("uses_left");
            e.HasIndex(r => r.TokenHash).IsUnique();
            e.HasIndex(r => r.ExpiresAt);
        });

        modelBuilder.Entity<DocumentRow>(e =>
        {
            e.ToTable("documents");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(r => r.PartyId).HasColumnName("party_id");
            e.Property(r => r.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.Name).HasColumnName("name").HasMaxLength(DocumentRequest.MaxNameLength);
            e.Property(r => r.Access).HasColumnName("access").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.FeedsInventory).HasColumnName("feeds_inventory");
            e.Property(r => r.Ended).HasColumnName("ended");
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
            e.HasIndex(r => r.PartyId);
        });

        modelBuilder.Entity<DeletedPartyRow>(e =>
        {
            e.ToTable("deleted_parties");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(r => r.DeletedAt).HasColumnName("deleted_at");
            e.Property(r => r.InventoryDeleted).HasColumnName("inventory_deleted");
            e.Property(r => r.ContentsDeleted).HasColumnName("contents_deleted");
        });

        modelBuilder.Entity<FreePhotosRow>(e =>
        {
            e.ToTable("free_photos");
            e.HasKey(r => new { r.Person, r.Month });
            e.Property(r => r.Person).HasColumnName("person").HasMaxLength(64);
            e.Property(r => r.Month).HasColumnName("month");
            e.Property(r => r.PartyId).HasColumnName("party_id");
        });

        modelBuilder.Entity<NewPartyRow>(e =>
        {
            e.ToTable("new_parties");
            e.HasKey(r => r.PartyId);
            e.Property(r => r.PartyId).HasColumnName("party_id").ValueGeneratedNever();
            e.Property(r => r.Person).HasColumnName("person").HasMaxLength(64);
            e.Property(r => r.MadeAt).HasColumnName("made_at");
            e.HasIndex(r => new { r.Person, r.MadeAt });
        });

        modelBuilder.Entity<ExportRow>(e =>
        {
            e.ToTable("exports");
            e.HasKey(r => r.Id);
            e.HasOne<PartyRow>().WithMany().HasForeignKey(r => r.PartyId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(r => r.PartyId).HasColumnName("party_id");
            e.Property(r => r.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.StartedAt).HasColumnName("started_at");
            e.Property(r => r.FinishedAt).HasColumnName("finished_at");
            e.Property(r => r.ExpiresAt).HasColumnName("expires_at");
            e.Property(r => r.Bytes).HasColumnName("bytes");
            e.HasIndex(r => r.PartyId).IsUnique();
        });

        modelBuilder.Entity<TraceRow>(e =>
        {
            e.ToTable("traces");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id");
        });
    }

    private sealed class UnixMilliseconds() : ValueConverter<DateTimeOffset, long>(
        time => time.ToUnixTimeMilliseconds(),
        stored => DateTimeOffset.FromUnixTimeMilliseconds(stored));
}

/// <summary>
/// Lets <c>dotnet ef migrations add &lt;Name&gt; --project Checkme.Accounts</c> build the model without starting
/// the gateway. The connection string is never opened by that command.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AccountsDbContext>
{
    public AccountsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AccountsDbContext>().UseSqlite("Data Source=design-time.db").Options);
}
