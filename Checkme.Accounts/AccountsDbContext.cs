using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Checkme.Accounts;

/// <summary>Table <c>accounts</c>: one person, known by provider and the provider's subject. Nothing else is kept.</summary>
public sealed class AccountRow
{
    public Guid Id { get; set; }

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

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Table <c>members</c>: who belongs to which party.</summary>
public sealed class MemberRow
{
    public Guid PartyId { get; set; }

    public Guid AccountId { get; set; }

    public PartyRole Role { get; set; }

    public DateTimeOffset JoinedAt { get; set; }
}

/// <summary>EF Core context for the accounts database, a SQLite file of its own (accounts-v1.md rule 6).</summary>
public sealed class AccountsDbContext(DbContextOptions<AccountsDbContext> options) : DbContext(options)
{
    public DbSet<AccountRow> Accounts => Set<AccountRow>();

    public DbSet<SessionRow> Sessions => Set<SessionRow>();

    public DbSet<PartyRow> Parties => Set<PartyRow>();

    public DbSet<MemberRow> Members => Set<MemberRow>();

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
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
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
