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
// What came back over HTTP for one request. Status 0 means no response arrived, and
// TransportError says why. Receipt is the parsed body, or JSON null when the body is empty
// or not valid JSON. It is never default(JsonElement), which throws as soon as it is read.
public sealed record Reply(int Status, string Body, JsonElement Receipt, string? TransportError)
{
    private static readonly JsonElement JsonNull = JsonSerializer.SerializeToElement<object?>(null);

    public static Reply Received(int status, string body)
    {
        TryParse(body, out var receipt);
        return new Reply(status, body, receipt, null);
    }

    public static Reply Lost(string error) => new(0, "", JsonNull, error);

    internal static bool TryParse(string body, out JsonElement value)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            value = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            value = JsonNull;
            return false;
        }
    }
}

public sealed record Observation(int Status, string Body, JsonElement Receipt, string? TransportError,
    State State, long StartVersion, long EndVersion, ChangedKey[] ChangedKeys);
public sealed record Allocation(string OrderId, long Expected, long Legacy, long Modern);
// ReceiptsMatch is null when either reply was lost, so the receipts could not be compared.
// The MissingRows arrays list rows a new order should have written that are absent after a
// lost reply. Their absence proves nothing, so they are not violations.
public sealed record Assessment(bool? ReceiptsMatch, bool StateMatches, Allocation[] ByOrder,
    string[] LegacyViolations, string[] ModernViolations, string[] LegacyMissingRows, string[] ModernMissingRows)
{
    // A proven violation or difference blocks. Otherwise a lost reply leaves the step Inconclusive.
    // When rows are missing, the ledgers differ only because of that missing evidence.
    public string Verdict =>
        LegacyViolations.Length != 0 || ModernViolations.Length != 0 || ReceiptsMatch == false ||
        (!StateMatches && !HasMissingRows())
            ? "Blocked"
            : ReceiptsMatch is null ? "Inconclusive" : "Passed";

    public bool HasMissingRows() => LegacyMissingRows.Length != 0 || ModernMissingRows.Length != 0;
}
