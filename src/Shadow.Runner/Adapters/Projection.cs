using Microsoft.Data.SqlClient;
using Shadow.Core;

namespace Shadow.Runner.Adapters;

// Raw physical keys are kept on their own side. They permit recovery of a deleted row's prior owner.
public sealed record Projection(State State, Dictionary<(string Table, string Key),string> Owners);
public sealed record TrackedTable(string Name, string PrimaryKey);
// The table and column that hold a payment, where a payment-write fault is injected.
public sealed record PaymentTable(string Name, string PaymentIdColumn);

public interface IProjection
{
    TrackedTable[] Tables { get; }
    PaymentTable Payments { get; }
    Task<Projection> ReadAsync(SqlConnection db, SqlTransaction transaction);
}

public sealed class LegacyProjection : IProjection
{
    public TrackedTable[] Tables => [new("Tickets", "RowNo")];
    // Legacy holds the payment on the ticket itself, so its payment write is the Tickets row.
    public PaymentTable Payments => new("Tickets", "Remittance");

    public async Task<Projection> ReadAsync(SqlConnection db, SqlTransaction tx)
    {
        List<Order> orders = [];
        List<Capture> captures = [];
        Dictionary<(string, string),string> owners = [];
        const string sql = """
            SELECT CONVERT(varchar(64),RowNo), TicketNo, Buyer, Remittance, IsGold,
                   Gross, Discount, Paid, BuyerName FROM dbo.Tickets
            """;
        await using var query = new SqlCommand(sql, db, tx);
        await using var rows = await query.ExecuteReaderAsync();
        while (await rows.ReadAsync())
        {
            var id = rows.GetString(1);
            // Amounts are read exactly, never rounded: a history row can hold fractions of a cent.
            orders.Add(new Order(id, rows.GetString(2), rows.GetString(3), rows.GetBoolean(4) ? "Gold" : "Standard",
                Cents.FromDollars(rows.GetDecimal(5)), Cents.FromDollars(rows.GetDecimal(6)), rows.GetString(8)));
            captures.Add(new Capture(rows.GetString(3), id, Cents.FromDollars(rows.GetDecimal(7))));
            owners.Add(("Tickets", rows.GetString(0)), id);
        }
        return new Projection(State.From(orders, captures), owners);
    }
}

public sealed class ModernProjection : IProjection
{
    // IdempotencyKeys is modern's own bookkeeping. It is read so every change to it is tracked and
    // owned, but the contract never judges its rows: only a replay shows whether it is right.
    public TrackedTable[] Tables =>
        [new("Purchases", "Id"), new("Captures", "Id"), new("IdempotencyKeys", "Id"), new("MigrationExceptions", "Id")];
    public PaymentTable Payments => new("Captures", "PaymentId");

    public async Task<Projection> ReadAsync(SqlConnection db, SqlTransaction tx)
    {
        List<Order> orders = [];
        List<Capture> captures = [];
        Dictionary<(string, string),string> owners = [];
        const string sql = """
            SELECT CONVERT(varchar(64),Id), Code, Account, Tier, GrossCents, SavingCents, PaymentReference, AccountName
            FROM dbo.Purchases;
            SELECT CONVERT(varchar(64),c.Id), c.PaymentId, p.Code, c.AmountCents
            FROM dbo.Captures c LEFT JOIN dbo.Purchases p ON c.PurchaseId = p.Id;
            SELECT CONVERT(varchar(64),Id), LegacyKey, Reason FROM dbo.MigrationExceptions;
            SELECT CONVERT(varchar(64),k.Id), p.Code FROM dbo.IdempotencyKeys k LEFT JOIN dbo.Purchases p ON k.PurchaseId = p.Id;
            """;
        await using var query = new SqlCommand(sql, db, tx);
        await using var rows = await query.ExecuteReaderAsync();
        while (await rows.ReadAsync())
        {
            var id = rows.GetString(1);
            orders.Add(new Order(id, rows.GetString(2), rows.GetString(6), rows.GetString(3),
                rows.GetInt64(4), rows.GetInt64(5), rows.GetString(7)));
            owners.Add(("Purchases", rows.GetString(0)), id);
        }

        await rows.NextResultAsync();
        while (await rows.ReadAsync())
        {
            var owner = rows.IsDBNull(2) ? "<unassigned>" : rows.GetString(2);
            captures.Add(new Capture(rows.GetString(1), owner, rows.GetInt64(3)));
            owners.Add(("Captures", rows.GetString(0)), owner);
        }

        // The migration's exceptions. Each is owned by the legacy order ID it lists.
        List<MigrationException> exceptions = [];
        await rows.NextResultAsync();
        while (await rows.ReadAsync())
        {
            exceptions.Add(new MigrationException(rows.GetString(1), rows.GetString(2)));
            owners.Add(("MigrationExceptions", rows.GetString(0)), rows.GetString(1));
        }

        // Only who owns each idempotency row, for Change Tracking.
        await rows.NextResultAsync();
        while (await rows.ReadAsync())
            owners.Add(("IdempotencyKeys", rows.GetString(0)), rows.IsDBNull(1) ? "<unassigned>" : rows.GetString(1));
        return new Projection(State.From(orders, captures, exceptions), owners);
    }
}
