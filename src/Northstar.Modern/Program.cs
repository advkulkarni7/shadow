using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<Store>(options => options.UseSqlServer(
    builder.Configuration.GetConnectionString("Store") ?? throw new InvalidOperationException("Set ConnectionStrings__Store.")));

// One known teaching variant per process. A request can never toggle the variant. truncate-cents,
// silent-drop and no-backfill are the migrator's; this app accepts their names and behaves as clean.
var variant = builder.Configuration["NORTHSTAR_VARIANT"] ?? "clean";
if (variant is not ("clean" or "mispost" or "duplicate" or "rounding" or "no-gold" or "missing-field" or "zero-subtotal"
    or "garbled-name" or "split-save" or "truncate-cents" or "silent-drop" or "no-backfill"))
    throw new InvalidOperationException("Unknown teaching variant.");
// The zero-subtotal variant's off-by-one: validation lets a subtotal of 0 through.
if (variant == "zero-subtotal") Checkout.LowestSubtotalCents = 0;
// The garbled-name variant's column type: names go into varchar(100), which drops what Windows-1252 cannot hold.
if (variant == "garbled-name") Store.NamesInCodePage = true;

var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<Store>().Database.EnsureCreatedAsync();

app.MapPost("/checkout", async Task<IResult> (Checkout x, Store db) =>
{
    if (!x.Valid()) return Results.BadRequest();
    // A retry or a conflict is recognized only through the idempotency table.
    var prior = await db.IdempotencyKeys
        .Where(k => (k.Kind == IdempotencyKey.Order && k.BusinessKey == x.OrderId) ||
                    (k.Kind == IdempotencyKey.Payment && k.BusinessKey == x.PaymentId))
        .Select(k => k.PurchaseId).Distinct().ToListAsync();
    if (prior.Count > 1) return Results.Conflict();
    var order = prior.Count == 0 ? null : await db.Purchases.SingleAsync(p => p.Id == prior[0]);
    if (order is not null)
    {
        if (order.Code != x.OrderId || order.PaymentReference != x.PaymentId ||
            order.Account != x.CustomerId || order.AccountName != x.CustomerName ||
            order.GrossCents != x.SubtotalCents || order.Tier != x.Tier)
            return Results.Conflict();
        if (variant != "duplicate") return Receipt(order, variant);
    }
    else
    {
        var rounding = variant == "rounding" ? MidpointRounding.ToEven : MidpointRounding.AwayFromZero;
        var saving = x.Tier == "Gold" && variant != "no-gold"
            ? (long)Math.Round(x.SubtotalCents / 10m, rounding) : 0L;
        order = new Purchase
        {
            Code = x.OrderId, Account = x.CustomerId, AccountName = x.CustomerName, Tier = x.Tier, GrossCents = x.SubtotalCents,
            PaymentReference = x.PaymentId, SavingCents = saving
        };
        db.Purchases.Add(order);
        // The order ID and payment ID are claimed in the same transaction as the purchase.
        db.IdempotencyKeys.AddRange(
            new IdempotencyKey { Kind = IdempotencyKey.Order, BusinessKey = x.OrderId, PurchaseId = order.Id },
            new IdempotencyKey { Kind = IdempotencyKey.Payment, BusinessKey = x.PaymentId, PurchaseId = order.Id });
        // The split-save variant commits the order in its own transaction, before the payment, so a
        // payment write that fails afterwards leaves the order behind.
        if (variant == "split-save") await db.SaveChangesAsync();
    }

    var owner = order.Id;
    if (variant == "mispost")
    {
        // Reproduce the wrong-account bug using an existing order, never a hard-coded test ID.
        var earlier = await db.Purchases.AsNoTracking().OrderBy(p => p.Code)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        owner = earlier ?? owner;
    }

    db.Captures.Add(new Capture
    {
        PurchaseId = owner, PaymentId = x.PaymentId, AmountCents = order.GrossCents - order.SavingCents
    });
    await db.SaveChangesAsync();
    return Receipt(order, variant);
});

await app.StartAsync();
Console.WriteLine("READY " + app.Urls.Single());
await app.WaitForShutdownAsync();

static IResult Receipt(Purchase p, string variant)
{
    Dictionary<string, object> fields = new()
    {
        ["orderId"] = p.Code, ["customerId"] = p.Account, ["customerName"] = p.AccountName, ["paymentId"] = p.PaymentReference,
        ["subtotalCents"] = p.GrossCents, ["discountCents"] = p.SavingCents,
        ["totalCents"] = p.GrossCents - p.SavingCents, ["receiptId"] = Guid.NewGuid(),
        ["processedAtUtc"] = DateTime.UtcNow
    };
    if (variant == "missing-field") fields.Remove("customerId");
    return Results.Ok(fields);
}

record Checkout(string RequestId, string OrderId, string PaymentId, string CustomerId,
    string Tier, long SubtotalCents, string CustomerName)
{
    public static long LowestSubtotalCents { get; set; } = 1;

    public bool Valid() => SubtotalCents >= LowestSubtotalCents && SubtotalCents <= 100_000_000 && Tier is "Gold" or "Standard" &&
        CustomerName is { Length: >= 1 and <= 100 } &&
        new[] { RequestId, OrderId, PaymentId, CustomerId }.All(s => s is { Length: >= 1 and <= 48 }
            && s.All(ch => ch == '-' || char.IsAsciiDigit(ch) || char.IsAsciiLetterUpper(ch)));
}
