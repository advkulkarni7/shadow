using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shadow.Core;

// Independent oracle for the two valid, ordered checkout fixtures in scenarios/.
// Never read an expected amount, owner or contract from either target.
public sealed class Rules
{
    private readonly Dictionary<string, Order> orders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Capture> payments = new(StringComparer.Ordinal);

    public Assessment Check(Checkout input, Observation legacy, Observation modern)
    {
        var discount = input.Tier switch
        {
            "Standard" => 0L,
            "Gold" => checked((input.SubtotalCents + 5) / 10),
            _ => throw new InvalidDataException("Unknown fixture tier.")
        };
        var order = new Order(input.OrderId, input.CustomerId, input.PaymentId, input.Tier, input.SubtotalCents, discount);
        var capture = new Capture(input.PaymentId, input.OrderId, input.SubtotalCents - discount);
        var retry = payments.TryGetValue(input.PaymentId, out var previous);
        if (retry || orders.ContainsKey(input.OrderId))
        {
            if (previous != capture || orders.GetValueOrDefault(input.OrderId) != order)
                throw new InvalidDataException("This suite accepts only new orders and exact business retries.");
        }
        else
        {
            orders.Add(order.OrderId, order);
            payments.Add(capture.PaymentId, capture);
        }

        var expected = State.From(orders.Values, payments.Values);
        var receipt = JsonSerializer.SerializeToNode(new
        {
            orderId = input.OrderId, paymentId = input.PaymentId, customerId = input.CustomerId,
            subtotalCents = input.SubtotalCents, discountCents = discount, totalCents = capture.Cents
        })!;
        var left = Evaluate(legacy, expected, receipt, retry, input.OrderId);
        var right = Evaluate(modern, expected, receipt, retry, input.OrderId);

        var a = Totals(expected);
        var b = Totals(legacy.State);
        var c = Totals(modern.State);
        var allocations = a.Keys.Union(b.Keys).Union(c.Keys).Order(StringComparer.Ordinal)
            .Select(id => new Allocation(id, a.GetValueOrDefault(id),
                b.GetValueOrDefault(id), c.GetValueOrDefault(id))).ToArray();

        // Receipts can only be compared when both replies arrived.
        bool? receiptsMatch = legacy.TransportError is null && modern.TransportError is null
            ? legacy.Status == modern.Status &&
              JsonNode.DeepEquals(BusinessReceipt(legacy.Receipt), BusinessReceipt(modern.Receipt))
            : null;
        return new Assessment(receiptsMatch, legacy.State.Equivalent(modern.State), allocations, left, right);
    }

    private static Dictionary<string,long> Totals(State state) => state.Captures
        .GroupBy(x => x.OrderId).ToDictionary(g => g.Key, g => g.Sum(x => x.Cents));

    private static JsonNode? BusinessReceipt(JsonElement value)
    {
        var node = JsonNode.Parse(value.GetRawText());
        if (node is JsonObject obj)
        {
            obj.Remove("receiptId");
            obj.Remove("processedAtUtc");
        }
        return node;
    }

    // Checks the HTTP reply that did arrive. An empty or malformed body is a violation.
    private static List<string> ReplyFailures(Observation actual, JsonNode expectedReceipt)
    {
        List<string> failures = [];
        if (actual.Status != 200) failures.Add($"Expected HTTP 200, got {actual.Status}.");
        if (actual.Body.Length == 0)
        {
            failures.Add("Response body is empty.");
            return failures;
        }
        if (!Reply.TryParse(actual.Body, out _))
        {
            failures.Add("Response body is not valid JSON.");
            return failures;
        }

        var json = actual.Receipt;
        if (json.ValueKind != JsonValueKind.Object ||
            !json.TryGetProperty("receiptId", out var id) ||
            id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out _) ||
            !json.TryGetProperty("processedAtUtc", out var when) ||
            when.ValueKind != JsonValueKind.String ||
            !when.TryGetDateTimeOffset(out var instant) || instant.Offset != TimeSpan.Zero ||
            !(when.GetString()!.EndsWith('Z') || when.GetString()!.EndsWith("+00:00", StringComparison.Ordinal)))
            failures.Add("Missing or invalid receiptId or processedAtUtc.");
        if (!JsonNode.DeepEquals(BusinessReceipt(json), expectedReceipt))
            failures.Add("Receipt shape or value violates the checkout contract.");
        return failures;
    }

    private static string[] Evaluate(Observation actual, State expected, JsonNode expectedReceipt,
        bool retry, string orderId)
    {
        // A lost reply is missing evidence, not a violation. Skip the HTTP checks and judge only
        // the database. If the ledger is also correct, the step ends up Inconclusive.
        List<string> failures = actual.TransportError is null ? ReplyFailures(actual, expectedReceipt) : [];

        if (!actual.State.Orders.SequenceEqual(expected.Orders))
            failures.Add("Order set, customer, payment reference, tier, subtotal or discount differs from the specification.");
        var byPayment = actual.State.Captures.ToLookup(c => c.PaymentId);
        foreach (var want in expected.Captures)
        {
            var found = byPayment[want.PaymentId].ToArray();
            if (found.Length != 1)
                failures.Add($"{want.PaymentId}: expected 1 capture, found {found.Length}.");
            foreach (var row in found)
            {
                if (row.OrderId != want.OrderId)
                    failures.Add($"{want.PaymentId}: expected owner {want.OrderId}, found {row.OrderId}.");
                if (row.Cents != want.Cents)
                    failures.Add($"{want.PaymentId}: expected {want.Cents} cents, found {row.Cents}.");
            }
        }
        var known = expected.Captures.Select(c => c.PaymentId).ToHashSet();
        foreach (var extra in actual.State.Captures.Where(c => !known.Contains(c.PaymentId)))
            failures.Add($"Unexpected capture {extra.PaymentId} on {extra.OrderId}.");
        if (retry && actual.ChangedKeys.Length > 0)
            failures.Add("Retry wrote to the ledger.");
        foreach (var change in actual.ChangedKeys)
        {
            if (change.Operation != "I" || change.CurrentOwner != orderId)
                failures.Add($"Unexpected {change.Operation} on {change.Table}, " +
                    $"owner {change.PreviousOwner ?? "none"} -> {change.CurrentOwner ?? "none"}.");
        }
        return failures.ToArray();
    }
}
