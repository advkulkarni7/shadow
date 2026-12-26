namespace Shadow.Core;

// The contract's cutover rules (docs/northstar-v2.md, "The cutover"), written from the contract
// and never from the migrator's code: which history rows are clean, and what each one becomes.
public static class Migration
{
    // The first rule a history row breaks, as a short reason, or null when the row is clean.
    public static string? Problem(HistoryRow row)
    {
        if (!Validation.IsId(row.OrderId)) return "order ID is not in the current format";
        if (!Validation.IsId(row.PaymentId)) return "payment ID is not in the current format";
        if (!Validation.IsId(row.CustomerId)) return "customer ID is missing or not in the current format";
        if (row.CustomerName.Length is < 1 or > Validation.MaxNameLength) return "customer name is not 1 to 100 UTF-16 code units";
        var subtotal = Cents.FromDollars(row.Subtotal);
        if (subtotal != decimal.Truncate(subtotal) ||
            subtotal < Validation.MinSubtotalCents || subtotal > Validation.MaxSubtotalCents)
            return "subtotal is not a whole number of cents from $0.01 to $1,000,000.00";
        if (row.Discount < 0 || row.Discount > row.Subtotal) return "discount is negative or more than the subtotal";
        if (row.Paid != row.Subtotal - row.Discount) return "payment does not equal subtotal minus discount";
        return null;
    }

    // A history row exactly as legacy holds it: an order and the payment on it, to the fraction of a cent.
    public static (Order Order, Capture Capture) AsLegacy(HistoryRow row) =>
        (new Order(row.OrderId, row.CustomerId, row.PaymentId, row.Tier,
                Cents.FromDollars(row.Subtotal), Cents.FromDollars(row.Discount), row.CustomerName),
            new Capture(row.PaymentId, row.OrderId, Cents.FromDollars(row.Paid)));

    // What a clean row becomes in modern. The discount is rounded half up to a whole cent, and the
    // capture is the subtotal minus that discount; legacy's stored payment is not copied.
    public static (Order Order, Capture Capture) AsModern(HistoryRow row)
    {
        var subtotal = Cents.FromDollars(row.Subtotal);
        var discount = Math.Round(Cents.FromDollars(row.Discount), MidpointRounding.AwayFromZero);
        return (new Order(row.OrderId, row.CustomerId, row.PaymentId, row.Tier, subtotal, discount, row.CustomerName),
            new Capture(row.PaymentId, row.OrderId, subtotal - discount));
    }

    // Legacy right after its history was written: every row, clean or dirty, exactly as written.
    public static State Legacy(IEnumerable<HistoryRow> history)
    {
        var rows = history.Select(AsLegacy).ToArray();
        return State.From(rows.Select(r => r.Order), rows.Select(r => r.Capture));
    }

    // Modern right after a correct migration: every clean row converted, every dirty row listed.
    public static State Modern(IEnumerable<HistoryRow> history)
    {
        var rows = history.ToArray();
        var clean = rows.Where(r => Problem(r) is null).Select(AsModern).ToArray();
        return State.From(clean.Select(r => r.Order), clean.Select(r => r.Capture),
            rows.Where(r => Problem(r) is not null).Select(r => new MigrationException(r.OrderId, Problem(r)!)));
    }

    // Applies the migration rules to legacy's history tickets, as legacy holds them: each as one
    // order and the payment on it.
    public static State Apply(State legacy)
    {
        var paid = legacy.Captures.ToLookup(c => c.PaymentId);
        var tickets = legacy.Orders.Select(o => new HistoryRow(o.OrderId, o.CustomerId, o.CustomerName, o.PaymentReference,
            o.Tier, o.SubtotalCents / 100m, o.DiscountCents / 100m, paid[o.PaymentReference].Sum(c => c.Cents) / 100m));
        return Modern(tickets);
    }
}
