using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<Book>(options => options.UseSqlServer(
    builder.Configuration.GetConnectionString("Store") ?? throw new InvalidOperationException("Set ConnectionStrings__Store.")));
var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<Book>().Database.EnsureCreatedAsync();

app.MapPost("/checkout", async Task<IResult> (TicketRequest x, Book db) =>
{
    if (!x.Valid()) return Results.BadRequest();

    var rows = await db.Tickets.Where(t => t.TicketNo == x.OrderId || t.Remittance == x.PaymentId)
        .ToListAsync();
    if (rows.Count != 0)
    {
        var row = rows[0];
        if (rows.Count != 1 || row.TicketNo != x.OrderId || row.Remittance != x.PaymentId ||
            row.Buyer != x.CustomerId || row.BuyerName != x.CustomerName || row.IsGold != (x.Tier == "Gold") ||
            row.Gross != x.SubtotalCents / 100m)
            return Results.Conflict();
        return Receipt(row);
    }

    var gross = x.SubtotalCents / 100m;
    var discount = x.Tier == "Gold" ? decimal.Round(gross * 0.10m, 2, MidpointRounding.AwayFromZero) : 0m;
    var ticket = new Ticket
    {
        TicketNo = x.OrderId, Buyer = x.CustomerId, BuyerName = x.CustomerName, Remittance = x.PaymentId, IsGold = x.Tier == "Gold",
        Gross = gross, Discount = discount, Paid = gross - discount
    };
    db.Tickets.Add(ticket);
    await db.SaveChangesAsync();
    return Receipt(ticket);
});

await app.StartAsync();
Console.WriteLine("READY " + app.Urls.Single());
await app.WaitForShutdownAsync();

static IResult Receipt(Ticket ticket) => Results.Ok(new
{
    orderId = ticket.TicketNo, paymentId = ticket.Remittance, customerId = ticket.Buyer, customerName = ticket.BuyerName,
    subtotalCents = (long)(ticket.Gross * 100), discountCents = (long)(ticket.Discount * 100),
    totalCents = (long)(ticket.Paid * 100), receiptId = Guid.NewGuid(), processedAtUtc = DateTime.UtcNow
});

record TicketRequest(string RequestId, string OrderId, string PaymentId, string CustomerId,
    string Tier, long SubtotalCents, string CustomerName)
{
    public bool Valid() => SubtotalCents is > 0 and <= 100_000_000 &&
        Tier is "Gold" or "Standard" && CustomerName is { Length: >= 1 and <= 100 } &&
        new[] { RequestId, OrderId, PaymentId, CustomerId }.All(s =>
            s is not null && Regex.IsMatch(s, @"\A[A-Z0-9-]{1,48}\z"));
}

sealed class Book(DbContextOptions<Book> options) : DbContext(options)
{
    public DbSet<Ticket> Tickets => Set<Ticket>();
}

[Index(nameof(TicketNo), IsUnique = true)]
[Index(nameof(Remittance), IsUnique = true)]
sealed class Ticket
{
    [Key] public long RowNo { get; set; }
    [MaxLength(48)] public required string TicketNo { get; init; }
    [MaxLength(48)] public required string Buyer { get; init; }
    [MaxLength(100)] public required string BuyerName { get; init; } // nvarchar(100): the name exactly as sent
    [MaxLength(48)] public required string Remittance { get; init; }
    public bool IsGold { get; init; }
    // Four decimal places: an older pricing rule left sub-cent discounts. This checkout writes whole cents.
    [Precision(19, 4)] public decimal Gross { get; init; }
    [Precision(19, 4)] public decimal Discount { get; init; }
    [Precision(19, 4)] public decimal Paid { get; init; }
}
