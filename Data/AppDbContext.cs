using Microsoft.EntityFrameworkCore;
using PharmaLedger.Api.Domain;

namespace PharmaLedger.Api.Data;

public static class Sequences
{
    public const string Journal = "JournalEntryNumbers";
    public const string Order = "OrderNumbers";
}

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<Partner> Partners => Set<Partner>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<B2BOrder> Orders => Set<B2BOrder>();
    public DbSet<B2BOrderLine> OrderLines => Set<B2BOrderLine>();
    public DbSet<RegulatoryDocument> Documents => Set<RegulatoryDocument>();

    /// <summary>Gets the next value from a SQL Server sequence (gap-free numbering is not guaranteed, uniqueness is).</summary>
    public async Task<int> NextAsync(string sequence, CancellationToken ct)
    {
        var sql = sequence switch
        {
            Sequences.Journal => "SELECT NEXT VALUE FOR dbo.JournalEntryNumbers AS Value",
            Sequences.Order => "SELECT NEXT VALUE FOR dbo.OrderNumbers AS Value",
            _ => throw new ArgumentException($"Unknown sequence '{sequence}'.")
        };
        var rows = await Database.SqlQueryRaw<int>(sql).ToListAsync(ct);
        return rows[0];
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasSequence<int>(Sequences.Journal).StartsAt(1).IncrementsBy(1);
        b.HasSequence<int>(Sequences.Order).StartsAt(1).IncrementsBy(1);

        b.Entity<Account>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(20);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => x.Code).IsUnique();
        });

        b.Entity<JournalEntry>(e =>
        {
            e.Property(x => x.EntryNumber).HasMaxLength(30);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.ReferenceType).HasMaxLength(50);
            e.Property(x => x.ReferenceId).HasMaxLength(100);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            e.HasIndex(x => x.EntryNumber).IsUnique();
            e.HasIndex(x => x.PostingDate);
            // An entry can be reversed at most once.
            e.HasIndex(x => x.ReversalOfId).IsUnique().HasFilter("[ReversalOfId] IS NOT NULL");
            e.HasMany(x => x.Lines).WithOne(x => x.JournalEntry).HasForeignKey(x => x.JournalEntryId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<JournalLine>(e =>
        {
            e.Property(x => x.Debit).HasPrecision(18, 2);
            e.Property(x => x.Credit).HasPrecision(18, 2);
            e.Property(x => x.Narration).HasMaxLength(300);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Partner>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.GstNumber).HasMaxLength(15);
            e.Property(x => x.DrugLicenseNumber).HasMaxLength(50);
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.ApprovedBy).HasMaxLength(200);
            e.HasIndex(x => x.GstNumber);
        });

        b.Entity<Product>(e =>
        {
            e.Property(x => x.Sku).HasMaxLength(50);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.HsnCode).HasMaxLength(10);
            e.Property(x => x.Schedule).HasMaxLength(20);
            e.Property(x => x.GstRatePercent).HasPrecision(5, 2);
            e.Property(x => x.ListPrice).HasPrecision(18, 2);
            e.HasIndex(x => x.Sku).IsUnique();
        });

        b.Entity<B2BOrder>(e =>
        {
            e.Property(x => x.OrderNumber).HasMaxLength(30);
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.NetTotal).HasPrecision(18, 2);
            e.Property(x => x.TaxTotal).HasPrecision(18, 2);
            e.Property(x => x.TotalAmount).HasPrecision(18, 2);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            e.HasIndex(x => x.OrderNumber).IsUnique();
            e.HasIndex(x => x.OrderDate);
            e.HasOne(x => x.Partner).WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<B2BOrderLine>(e =>
        {
            e.Property(x => x.BatchNumber).HasMaxLength(50);
            e.Property(x => x.Quantity).HasPrecision(18, 3);
            e.Property(x => x.UnitPrice).HasPrecision(18, 2);
            e.Property(x => x.NetAmount).HasPrecision(18, 2);
            e.Property(x => x.TaxAmount).HasPrecision(18, 2);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<RegulatoryDocument>(e =>
        {
            e.Property(x => x.DocumentType).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.OriginalFileName).HasMaxLength(260);
            e.Property(x => x.BlobName).HasMaxLength(500);
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.UploadedBy).HasMaxLength(200);
            e.HasIndex(x => x.PartnerId);
            e.HasIndex(x => x.OrderId);
        });
    }

    // ---- Ledger immutability: posted journal entries and lines can never be changed or deleted. ----

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardLedger();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        GuardLedger();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void GuardLedger()
    {
        var violation = ChangeTracker.Entries().Any(e =>
            (e.Entity is JournalEntry || e.Entity is JournalLine) &&
            (e.State == EntityState.Modified || e.State == EntityState.Deleted));
        if (violation)
            throw new DomainException("Posted ledger entries are immutable. Post a reversal entry instead.");
    }
}
