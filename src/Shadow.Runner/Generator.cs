using System.Globalization;
using System.Text;
using Shadow.Core;

namespace Shadow.Runner;

// Builds a seeded checkout scenario with only new orders and exact retries, because those are
// the only requests the contract judges. The same seed and size always give the same bytes:
// the random numbers come from SplitMix64 below, and the JSON is written by hand with LF endings.
public static class Generator
{
    public const int MinOrders = 3, MaxOrders = 9999;

    public static string Generate(ulong seed, int orders)
    {
        if (orders is < MinOrders or > MaxOrders)
            throw new ArgumentOutOfRangeException(nameof(orders), $"Use {MinOrders} to {MaxOrders} orders.");
        var random = new SplitMix64(seed);
        List<Checkout> requests = [];
        List<Checkout> placed = [];
        var halfCentSeen = false;

        for (var n = 1; n <= orders; n++)
        {
            // About a third of orders are Gold. Order 2 always is, so every scenario reaches the Gold rules.
            var gold = random.Below(3) == 0 || n == 2;
            long subtotal;
            if (gold && (!halfCentSeen || random.Below(2) == 0))
            {
                // Ends in 05, 25, 45, 65 or 85, so 10% ends in exactly half a cent and rounding a
                // half to even gives a different discount than rounding it up. 105 to 99,905 cents.
                subtotal = 20L * (5 + random.Below(4995)) + 5;
                halfCentSeen = true;
            }
            else subtotal = 100 + random.Below(99_901); // $1.00 to $1,000.00

            var order = new Checkout(Id("REQ", requests.Count + 1), Id("ORD", n), Id("CUS", 1 + random.Below(25)),
                Id("PAY", n), gold ? "Gold" : "Standard", subtotal);
            requests.Add(order);
            placed.Add(order);

            // About one order in ten is followed by an exact retry of an earlier order: the same
            // business payload under a new request ID. Order 3 always is, so retries are covered.
            if (random.Below(10) == 0 || n == 3)
            {
                var again = placed[random.Below(placed.Count)];
                requests.Add(again with { RequestId = Id("REQ", requests.Count + 1) });
            }
        }
        return Write(requests);
    }

    // Matches the contract's ID pattern [A-Z0-9-]{1,48}, so no JSON escaping is ever needed.
    private static string Id(string prefix, int number) => prefix + "-" + number.ToString("D4", CultureInfo.InvariantCulture);

    // One request per line, in the same layout as the hand-written scenarios.
    private static string Write(List<Checkout> requests)
    {
        var text = new StringBuilder("[\n");
        for (var i = 0; i < requests.Count; i++)
        {
            var r = requests[i];
            text.Append(CultureInfo.InvariantCulture,
                $"  {{ \"requestId\":\"{r.RequestId}\", \"orderId\":\"{r.OrderId}\", \"customerId\":\"{r.CustomerId}\", " +
                $"\"paymentId\":\"{r.PaymentId}\", \"tier\":\"{r.Tier}\", \"subtotalCents\":{r.SubtotalCents} }}");
            text.Append(i + 1 < requests.Count ? ",\n" : "\n");
        }
        return text.Append("]\n").ToString();
    }
}

// SplitMix64: a small, widely used generator. It is written out here so the sequence for a seed
// never changes with the .NET version, which System.Random does not promise.
internal sealed class SplitMix64(ulong seed)
{
    private ulong state = seed;

    public ulong Next()
    {
        state += 0x9E3779B97F4A7C15;
        var z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    // A number from 0 to n - 1. For the n used here the modulo bias is below one in 10^13.
    public int Below(int n) => (int)(Next() % (ulong)n);
}
