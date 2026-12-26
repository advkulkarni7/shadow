using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

// Northstar's cutover migration, run once before go-live. It reads every legacy ticket, copies
// each clean one into modern's Purchases and Captures and claims its IDs in IdempotencyKeys, and
// lists every other one in modern's MigrationExceptions with a reason. It only reads legacy's database, and writes modern's in one
// transaction, so a migration that fails part way leaves modern empty.
var legacyDb = Environment.GetEnvironmentVariable("ConnectionStrings__Legacy")
    ?? throw new InvalidOperationException("Set ConnectionStrings__Legacy.");
var modernDb = Environment.GetEnvironmentVariable("ConnectionStrings__Modern")
    ?? throw new InvalidOperationException("Set ConnectionStrings__Modern.");

// One known teaching variant per run, the same names the modern app knows. Only truncate-cents,
// silent-drop and no-backfill change the migration.
var variant = Environment.GetEnvironmentVariable("NORTHSTAR_VARIANT") ?? "clean";
if (variant is not ("clean" or "mispost" or "duplicate" or "rounding" or "no-gold" or "missing-field" or "zero-subtotal"
    or "garbled-name" or "split-save" or "truncate-cents" or "silent-drop" or "no-backfill"))
    throw new InvalidOperationException("Unknown teaching variant.");

List<Ticket> tickets = [];
await using (var legacy = new SqlConnection(legacyDb))
{
    await legacy.OpenAsync();
    await using var read = new SqlCommand(
        "SELECT TicketNo, Buyer, BuyerName, Remittance, IsGold, Gross, Discount, Paid FROM dbo.Tickets ORDER BY RowNo", legacy);
    await using var rows = await read.ExecuteReaderAsync();
    while (await rows.ReadAsync())
        tickets.Add(new Ticket(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
            rows.GetBoolean(4), rows.GetDecimal(5), rows.GetDecimal(6), rows.GetDecimal(7)));
}

await using var modern = new SqlConnection(modernDb);
await modern.OpenAsync();
await using var transaction = (SqlTransaction)await modern.BeginTransactionAsync();
int copied = 0, listed = 0;
foreach (var ticket in tickets)
{
    if (ticket.Problem() is { } reason)
    {
        // The silent-drop variant leaves a dirty ticket out without listing it.
        if (variant == "silent-drop") continue;
        await Execute("INSERT INTO dbo.MigrationExceptions (Id, LegacyKey, Reason) VALUES (@id, @key, @reason)",
            ("@id", Guid.NewGuid()), ("@key", ticket.TicketNo), ("@reason", reason));
        listed++;
        continue;
    }

    var gross = (long)(ticket.Gross * 100m);
    var discount = ticket.Discount * 100m;
    // A sub-cent discount rounds half up to a whole cent. The truncate-cents variant cuts it off instead.
    var saving = (long)(variant == "truncate-cents"
        ? decimal.Truncate(discount)
        : decimal.Round(discount, MidpointRounding.AwayFromZero));
    var purchase = Guid.NewGuid();
    await Execute("""
        INSERT INTO dbo.Purchases (Id, Code, PaymentReference, Account, AccountName, Tier, GrossCents, SavingCents)
        VALUES (@id, @code, @payment, @account, @name, @tier, @gross, @saving)
        """,
        ("@id", purchase), ("@code", ticket.TicketNo), ("@payment", ticket.Remittance), ("@account", ticket.Buyer),
        ("@name", ticket.BuyerName), ("@tier", ticket.IsGold ? "Gold" : "Standard"), ("@gross", gross), ("@saving", saving));
    // The payment is the subtotal minus the rounded discount, not legacy's stored amount.
    await Execute("INSERT INTO dbo.Captures (Id, PurchaseId, PaymentId, AmountCents) VALUES (@id, @purchase, @payment, @amount)",
        ("@id", Guid.NewGuid()), ("@purchase", purchase), ("@payment", ticket.Remittance), ("@amount", gross - saving));
    // Backfill modern's idempotency table, so a retry of a migrated order is recognized. The
    // no-backfill variant skips it.
    if (variant != "no-backfill")
        foreach (var (kind, key) in new[] { ("order", ticket.TicketNo), ("payment", ticket.Remittance) })
            await Execute("INSERT INTO dbo.IdempotencyKeys (Id, Kind, BusinessKey, PurchaseId) VALUES (@id, @kind, @key, @purchase)",
                ("@id", Guid.NewGuid()), ("@kind", kind), ("@key", key), ("@purchase", purchase));
    copied++;
}
await transaction.CommitAsync();
Console.WriteLine($"Copied {copied} tickets and listed {listed} as exceptions.");
return 0;

async Task Execute(string sql, params (string Name, object Value)[] values)
{
    await using var command = new SqlCommand(sql, modern, transaction);
    foreach (var (name, value) in values)
    {
        // Strings are nvarchar, so a name keeps every character unless the column cannot hold it.
        var parameter = value is string text
            ? new SqlParameter(name, SqlDbType.NVarChar, Math.Max(text.Length, 1)) { Value = text }
            : new SqlParameter(name, value);
        command.Parameters.Add(parameter);
    }
    await command.ExecuteNonQueryAsync();
}

// One legacy ticket, in legacy's units: dollars with up to four decimal places.
record Ticket(string TicketNo, string Buyer, string BuyerName, string Remittance, bool IsGold,
    decimal Gross, decimal Discount, decimal Paid)
{
    // Why the ticket cannot be copied, or null when it is clean. Today's checkout would refuse a
    // dirty ticket; the migration lists it instead of fixing it.
    public string? Problem()
    {
        if (!IsId(TicketNo)) return "order ID is not in the current format";
        if (!IsId(Remittance)) return "payment ID is not in the current format";
        if (!IsId(Buyer)) return "customer ID is missing or not in the current format";
        if (BuyerName.Length is < 1 or > 100) return "customer name is not 1 to 100 UTF-16 code units";
        var cents = Gross * 100m;
        if (cents != decimal.Truncate(cents) || cents < 1 || cents > 100_000_000)
            return "subtotal is not a whole number of cents from $0.01 to $1,000,000.00";
        if (Discount < 0 || Discount > Gross) return "discount is negative or more than the subtotal";
        if (Paid != Gross - Discount) return "payment does not equal subtotal minus discount";
        return null;
    }

    private static bool IsId(string value) => Regex.IsMatch(value, @"\A[A-Z0-9-]{1,48}\z");
}
