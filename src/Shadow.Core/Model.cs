using System.Text.Json;

namespace Shadow.Core;

public sealed record Checkout(string RequestId, string OrderId, string CustomerId,
    string PaymentId, string Tier, long SubtotalCents);

public sealed record Order(string OrderId, string CustomerId, string PaymentReference, string Tier,
    long SubtotalCents, long DiscountCents);
public sealed record Capture(string PaymentId, string OrderId, long Cents);

public sealed record State(Order[] Orders, Capture[] Captures)
{
    public static State Empty => new([], []);

    public static State From(IEnumerable<Order> orders, IEnumerable<Capture> captures) =>
        new(orders.OrderBy(x => x.OrderId, StringComparer.Ordinal).ToArray(),
            captures.OrderBy(x => x.PaymentId, StringComparer.Ordinal)
                .ThenBy(x => x.OrderId, StringComparer.Ordinal)
                .ThenBy(x => x.Cents).ToArray());

    public bool Equivalent(State other) =>
        Orders.SequenceEqual(other.Orders) && Captures.SequenceEqual(other.Captures);

    public long TotalCents => Captures.Sum(x => x.Cents);
}

public sealed record ChangedKey(string Table, string Key, string Operation, long Version,
    string? PreviousOwner, string? CurrentOwner);
public sealed record Observation(int Status, JsonElement Receipt, State State,
    long StartVersion, long EndVersion, ChangedKey[] ChangedKeys);
public sealed record Allocation(string OrderId, long Expected, long Legacy, long Modern);
public sealed record Assessment(bool ReceiptsMatch, bool StateMatches, Allocation[] ByOrder,
    string[] LegacyViolations, string[] ModernViolations)
{
    public string Verdict => !ReceiptsMatch || !StateMatches ||
        LegacyViolations.Length != 0 || ModernViolations.Length != 0 ? "Blocked" : "Passed";
}
