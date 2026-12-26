using System.Globalization;
using System.Text;
using Shadow.Core;

namespace Shadow.Runner;

// Builds a seeded cutover scenario: a history of legacy tickets written before go-live, then new
// orders and every other kind of request on top. The same seed and sizes always give the same
// bytes: the random numbers come from SplitMix64 below, and the JSON is written by hand with LF
// endings. Fixed positions give every defect variant a request that triggers it, on any seed.
public static class Generator
{
    public const int MinOrders = 6, MaxOrders = 9999, MinHistory = 8, MaxHistory = 999;

    // Customer names come from a second stream with its own seed, so they never shift any other field.
    private const ulong NameStream = 0x6E616D6573; // "names"

    // Mostly plain ASCII names, sometimes one whose accents fit Windows-1252.
    private static readonly string[] FirstNames =
        ["Ada", "Ben", "Chloe", "David", "Emma", "Farid", "Grace", "Hiro", "Isla", "Jamal", "Kofi", "Lena",
         "Marco", "Nadia", "Omar", "Priya", "Quinn", "Rosa", "Sam", "Tara", "Uma", "Victor", "Wen", "Yusuf"];
    private static readonly string[] LastNames =
        ["Okafor", "Smith", "Nguyen", "Garcia", "Kowalski", "Patel", "Andersen", "Rossi", "Haddad", "Kim",
         "Murphy", "Silva", "O'Neill", "Baker"];
    private static readonly string[] Windows1252Names =
        ["José Núñez", "Zoë Müller", "François Lefèvre", "Ingrid Sørensen", "Björn Åkesson", "Renée Dubé", "Joaquín Peña"];
    // Names with characters Windows-1252 cannot hold: Devanagari, Chinese, Polish, Vietnamese, an emoji.
    private static readonly string[] OutsideWindows1252Names =
        ["प्रिया शर्मा", "王芳", "Łukasz Wiśniewski", "Nguyễn Văn An", "Ana Lima 🌻"];

    // Boundary values that must be accepted: a one-letter name, a 100-unit name and 48-character IDs.
    private const string ShortestName = "Q";
    private static readonly string LongestName = string.Concat(Enumerable.Repeat("Anna-Lena ", 10));

    public static string Generate(ulong seed, int orders, int history)
    {
        if (orders is < MinOrders or > MaxOrders)
            throw new ArgumentOutOfRangeException(nameof(orders), $"Use {MinOrders} to {MaxOrders} orders.");
        if (history is < MinHistory or > MaxHistory)
            throw new ArgumentOutOfRangeException(nameof(history), $"Use {MinHistory} to {MaxHistory} history rows.");
        var random = new SplitMix64(seed);
        var names = new SplitMix64(seed ^ NameStream);
        var tickets = History(random, names, history);
        var requests = Requests(random, names, orders, tickets);
        return Write(tickets, requests);
    }

    // Legacy's tickets from before go-live. The first eight are fixed: a clean ticket in whole
    // cents, a Gold ticket whose discount ends in half a cent, a clean ticket with a name Windows-1252
    // cannot hold, and one of each kind of dirty ticket. The rest are mostly clean, and about one
    // in ten is dirty.
    private static List<HistoryRow> History(SplitMix64 random, SplitMix64 names, int count)
    {
        List<HistoryRow> rows = [];
        for (var h = 1; h <= count; h++)
        {
            var name = h == 3 ? Pick(names, OutsideWindows1252Names) : Name(names);
            var customer = Id("CUS", 1 + random.Below(25));
            var subtotal = 100 + random.Below(99_901);
            // About a third were Gold, priced by an older rule: 10% to four decimal places, so the
            // discount can hold fractions of a cent. Ticket 2 always is, with exactly half a cent.
            var gold = h == 2 || (h > 3 && random.Below(3) == 0);
            if (h == 2) subtotal = 10 * (10 + random.Below(9990)) + 5;
            var dollars = subtotal / 100m;
            var discount = gold ? subtotal / 1000m : 0m;
            var row = new HistoryRow(Id("ORD-H", h), customer, name, Id("PAY-H", h), gold ? "Gold" : "Standard",
                dollars, discount, dollars - discount);
            var dirtyKind = h switch { >= 4 and <= 8 => h - 4, _ when h > 8 && random.Below(10) == 0 => random.Below(5), _ => -1 };
            rows.Add(dirtyKind < 0 ? row : Dirty(row, dirtyKind));
        }
        return rows;
    }

    // One of the five kinds of dirty ticket legacy holds but its checkout would refuse today.
    private static HistoryRow Dirty(HistoryRow row, int kind) => kind switch
    {
        0 => row with { Paid = row.Paid - 5m },                         // the payment does not match
        1 => row with { CustomerId = "" },                              // no customer ID
        2 => row with { OrderId = row.OrderId.ToLowerInvariant() },     // an order ID in an old format
        3 => row with { Subtotal = 0m, Discount = 0m, Paid = 0m },      // a zero amount
        _ => row with { Subtotal = -row.Subtotal, Discount = 0m, Paid = -row.Subtotal }, // a negative amount
    };

    // The requests after go-live. Every new order may be preceded by a failed attempt and followed
    // by a retry, an invalid request or a conflict. Fixed positions: order 2 is Gold, order 3 has a
    // name outside Windows-1252 and is followed by a retry and by a retry of history ticket 1,
    // order 4 is at the lower limits and is followed by a conflict with history ticket 1, order 5 is
    // at the upper ID and name limits and is followed by a request with a zero subtotal, and order 6
    // fails once before it succeeds.
    private static List<Checkout> Requests(SplitMix64 random, SplitMix64 names, int orders, List<HistoryRow> history)
    {
        List<Checkout> requests = [];
        List<Checkout> placed = [];
        // Only clean history tickets in whole cents may be retried or reused: the contract does not
        // say what any other one returns.
        var reusable = history.Where(r => Migration.Problem(r) is null && r.Discount * 100m % 1 == 0)
            .Select(r => new Checkout("", r.OrderId, r.CustomerId, r.PaymentId, r.Tier, (long)(r.Subtotal * 100m), r.CustomerName))
            .ToList();
        int conflicts = 0, invalid = 0;
        var halfCentSeen = false;
        void Add(Checkout request) => requests.Add(request with { RequestId = Id("REQ", requests.Count + 1) });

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
            var name = n == 3 ? Pick(names, OutsideWindows1252Names) : Name(names);
            var order = new Checkout("", Id("ORD", n), Id("CUS", 1 + random.Below(25)), Id("PAY", n),
                gold ? "Gold" : "Standard", subtotal, name);
            if (n == 4) order = order with { Tier = "Standard", SubtotalCents = 1, CustomerName = ShortestName };
            if (n == 5)
                order = order with { OrderId = Long(order.OrderId!), PaymentId = Long(order.PaymentId!),
                    CustomerId = Long(order.CustomerId!), CustomerName = LongestName };

            // Order 6 always fails once, and so does about one order in fifty. Each succeeds when sent again.
            if (n == 6 || random.Below(50) == 0) Add(order with { Fault = Fault.PaymentWriteFails });
            Add(order);
            placed.Add(order);

            // About one order in ten is followed by an exact retry of an earlier order. Order 3 always is.
            if (random.Below(10) == 0 || n == 3) Add(placed[random.Below(placed.Count)]);
            // About one in fifteen is followed by a retry of a ticket from before go-live. Order 3 retries ticket 1.
            if (n == 3) Add(reusable[0]);
            else if (random.Below(15) == 0) Add(reusable[random.Below(reusable.Count)]);
            // About one in thirty is followed by a conflict. Order 4 reuses ticket 1's order ID with a new payment.
            if (n == 4) Add(reusable[0] with { PaymentId = Id("PAY-C", ++conflicts) });
            else if (random.Below(30) == 0)
            {
                var earlier = placed[random.Below(placed.Count)];
                Add(random.Below(2) == 0
                    ? earlier with { PaymentId = Id("PAY-C", ++conflicts) }
                    : earlier with { OrderId = Id("ORD-C", ++conflicts) });
            }
            // About one in twenty is followed by an invalid request. Order 5 is followed by a zero subtotal.
            if (n == 5) Add(Invalid(order, 0, ++invalid));
            else if (random.Below(20) == 0) Add(Invalid(order, 1 + random.Below(7), ++invalid));
        }
        return requests;
    }

    // A request that breaks one rule of the contract, with its own IDs so it touches nothing else.
    private static Checkout Invalid(Checkout template, int kind, int number)
    {
        var request = template with { OrderId = Id("ORD-X", number), PaymentId = Id("PAY-X", number), Fault = null };
        return kind switch
        {
            0 => request with { SubtotalCents = 0 },
            1 => request with { Tier = "Platinum" },
            2 => request with { SubtotalCents = 100_000_001 },
            3 => request with { OrderId = request.OrderId!.ToLowerInvariant() },
            4 => request with { PaymentId = request.PaymentId + new string('X', 49 - request.PaymentId!.Length) },
            5 => request with { CustomerId = null },
            6 => request with { CustomerName = "" },
            _ => request with { CustomerName = new string('A', 101) },
        };
    }

    private static string Name(SplitMix64 names) => names.Below(5) == 0
        ? Pick(names, Windows1252Names)
        : Pick(names, FirstNames) + " " + Pick(names, LastNames);

    private static string Pick(SplitMix64 random, string[] from) => from[random.Below(from.Length)];

    // Matches the contract's ID pattern [A-Z0-9-]{1,48}, so no JSON escaping is ever needed.
    private static string Id(string prefix, int number) => prefix + "-" + number.ToString("D4", CultureInfo.InvariantCulture);

    // An ID padded to exactly 48 characters, the longest the contract allows.
    private static string Long(string id) => id + "-" + new string('X', 47 - id.Length);

    // The same layout as the hand-written scenarios: one row or request per line. A field left out
    // of a request is not written. Names are written as UTF-8 text; none contains a quote, a
    // backslash or a control character, so none needs escaping.
    private static string Write(List<HistoryRow> history, List<Checkout> requests)
    {
        var text = new StringBuilder("{\n  \"history\": [\n");
        for (var i = 0; i < history.Count; i++)
        {
            var h = history[i];
            text.Append(CultureInfo.InvariantCulture,
                $"    {{ \"orderId\":\"{h.OrderId}\", \"customerId\":\"{h.CustomerId}\", \"customerName\":\"{h.CustomerName}\", " +
                $"\"paymentId\":\"{h.PaymentId}\", \"tier\":\"{h.Tier}\", \"subtotal\":{Amount(h.Subtotal)}, " +
                $"\"discount\":{Amount(h.Discount)}, \"paid\":{Amount(h.Paid)} }}");
            text.Append(i + 1 < history.Count ? ",\n" : "\n");
        }
        text.Append("  ],\n  \"requests\": [\n");
        for (var i = 0; i < requests.Count; i++)
        {
            var r = requests[i];
            List<string> fields = [$"\"requestId\":\"{r.RequestId}\"", $"\"orderId\":\"{r.OrderId}\""];
            if (r.CustomerId is not null) fields.Add($"\"customerId\":\"{r.CustomerId}\"");
            fields.Add($"\"customerName\":\"{r.CustomerName}\"");
            fields.Add($"\"paymentId\":\"{r.PaymentId}\"");
            fields.Add($"\"tier\":\"{r.Tier}\"");
            fields.Add(string.Create(CultureInfo.InvariantCulture, $"\"subtotalCents\":{r.SubtotalCents}"));
            if (r.Fault is not null) fields.Add($"\"fault\":\"{r.Fault}\"");
            text.Append("    { ").Append(string.Join(", ", fields)).Append(" }");
            text.Append(i + 1 < requests.Count ? ",\n" : "\n");
        }
        return text.Append("  ]\n}\n").ToString();
    }

    // Dollars with up to four decimal places and no trailing zeros, such as 100.05 or 10.005.
    private static string Amount(decimal dollars) => dollars.ToString("0.####", CultureInfo.InvariantCulture);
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
