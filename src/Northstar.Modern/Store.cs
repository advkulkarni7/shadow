using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

sealed class Store(DbContextOptions<Store> options) : DbContext(options)
{
    public DbSet<Purchase> Purchases => Set<Purchase>();
    public DbSet<Capture> Captures => Set<Capture>();
    // How a retry or a conflict is recognized: one row per order ID and one per payment ID.
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();
    // Written only by the cutover migration (Northstar.Migrator): the legacy tickets it left out.
    public DbSet<SkippedTicket> MigrationExceptions => Set<SkippedTicket>();

    // The garbled-name variant stores names in varchar(100) instead of nvarchar(100). A varchar
    // column holds only the characters of the database collation's code page, Windows-1252 here.
    public static bool NamesInCodePage { get; set; }

    protected override void OnModelCreating(ModelBuilder model)
    {
        if (NamesInCodePage) model.Entity<Purchase>().Property(p => p.AccountName).IsUnicode(false);
    }
}

[Index(nameof(Code), IsUnique = true)]
[Index(nameof(PaymentReference), IsUnique = true)]
sealed class Purchase
{
    public Guid Id { get; init; } = Guid.NewGuid();
    [MaxLength(48)] public required string Code { get; init; }
    [MaxLength(48)] public required string PaymentReference { get; init; }
    [MaxLength(48)] public required string Account { get; init; }
    [MaxLength(100)] public required string AccountName { get; init; } // nvarchar(100): the name exactly as sent
    [MaxLength(8)] public required string Tier { get; init; }
    public long GrossCents { get; init; }
    public long SavingCents { get; init; }
}

sealed class Capture
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid PurchaseId { get; init; }
    public Purchase Purchase { get; init; } = null!;
    [MaxLength(48)] public required string PaymentId { get; init; }
    public long AmountCents { get; init; }
}

// An order ID or a payment ID already used, and the purchase it belongs to. The checkout looks a
// request's IDs up here, never in Purchases. Each row is saved with its purchase, and the
// migration writes them for every migrated order.
[Index(nameof(Kind), nameof(BusinessKey), IsUnique = true)]
sealed class IdempotencyKey
{
    public const string Order = "order", Payment = "payment";

    public Guid Id { get; init; } = Guid.NewGuid();
    [MaxLength(8)] public required string Kind { get; init; }
    [MaxLength(48)] public required string BusinessKey { get; init; }
    public Guid PurchaseId { get; init; }
    public Purchase Purchase { get; init; } = null!;
}

// A legacy ticket the migration did not copy, with its legacy order ID and why.
sealed class SkippedTicket
{
    public Guid Id { get; init; } = Guid.NewGuid();
    [MaxLength(48)] public required string LegacyKey { get; init; }
    [MaxLength(200)] public required string Reason { get; init; }
}
