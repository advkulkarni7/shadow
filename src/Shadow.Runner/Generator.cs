using System.Globalization;
using System.Text;
using Shadow.Core;

namespace Shadow.Runner;

// Builds a seeded checkout scenario of new orders and exact retries. The same seed and size
// always give the same bytes: the random numbers come from SplitMix64 below, and the JSON is
// written by hand with LF endings.
public static class Generator
{
    public const int MinOrders = 3, MaxOrders = 9999;

    // Customer names come from a second stream with its own seed. The main stream draws exactly
    // the numbers it drew before names existed, so every other field of every request is unchanged.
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

    public static string Generate(ulong seed, int orders)
    {
        if (orders is < MinOrders or > MaxOrders)
            throw new ArgumentOutOfRangeException(nameof(orders), $"Use {MinOrders} to {MaxOrders} orders.");
        var random = new SplitMix64(seed);
        var names = new SplitMix64(seed ^ NameStream);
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
                Id("PAY", n), gold ? "Gold" : "Standard", subtotal, Name(names, n));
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

    // Order 3 always gets a name outside Windows-1252, so a column that cannot hold it is always caught.
    private static string Name(SplitMix64 names, int n)
    {
        if (n == 3) return OutsideWindows1252Names[names.Below(OutsideWindows1252Names.Length)];
        if (names.Below(5) == 0) return Windows1252Names[names.Below(Windows1252Names.Length)];
        return FirstNames[names.Below(FirstNames.Length)] + " " + LastNames[names.Below(LastNames.Length)];
    }

    // Matches the contract's ID pattern [A-Z0-9-]{1,48}, so no JSON escaping is ever needed.
    private static string Id(string prefix, int number) => prefix + "-" + number.ToString("D4", CultureInfo.InvariantCulture);

    // One request per line, in the same layout as the hand-written scenarios. Names are written
    // as UTF-8 text; none contains a quote, a backslash or a control character, so none needs escaping.
    private static string Write(List<Checkout> requests)
    {
        var text = new StringBuilder("[\n");
        for (var i = 0; i < requests.Count; i++)
        {
            var r = requests[i];
            text.Append(CultureInfo.InvariantCulture,
                $"  {{ \"requestId\":\"{r.RequestId}\", \"orderId\":\"{r.OrderId}\", \"customerId\":\"{r.CustomerId}\", " +
                $"\"customerName\":\"{r.CustomerName}\", " +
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
