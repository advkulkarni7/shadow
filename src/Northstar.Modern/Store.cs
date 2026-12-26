using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

sealed class Store(DbContextOptions<Store> options) : DbContext(options)
{
    public DbSet<Purchase> Purchases => Set<Purchase>();
    public DbSet<Capture> Captures => Set<Capture>();
}

[Index(nameof(Code), IsUnique = true)]
[Index(nameof(PaymentReference), IsUnique = true)]
sealed class Purchase
{
    public Guid Id { get; init; } = Guid.NewGuid();
    [MaxLength(48)] public required string Code { get; init; }
    [MaxLength(48)] public required string PaymentReference { get; init; }
    [MaxLength(48)] public required string Account { get; init; }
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
