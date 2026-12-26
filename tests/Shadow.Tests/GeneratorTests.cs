using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shadow.Core;
using Shadow.Runner;

namespace Shadow.Tests;

public sealed class GeneratorTests
{
    private static Checkout[] Parse(string json) => JsonSerializer.Deserialize<Checkout[]>(json, Experiment.Json)!;

    [Fact]
    public void The_same_seed_gives_the_same_bytes_and_another_seed_does_not()
    {
        Assert.Equal(Generator.Generate(42, 100), Generator.Generate(42, 100));
        Assert.NotEqual(Generator.Generate(42, 100), Generator.Generate(43, 100));
    }

    [Fact]
    public void The_committed_sample_100_is_exactly_what_seed_42_generates()
    {
        // Pins the bytes across machines and .NET versions: CI regenerates and compares.
        var file = Path.Combine(Lab.FindRoot(), "scenarios", "sample-100.json");
        Assert.Equal(Encoding.UTF8.GetBytes(Generator.Generate(42, 100)), File.ReadAllBytes(file));
    }

    [Theory]
    [InlineData(1UL, Generator.MinOrders)]
    [InlineData(42UL, 100)]
    [InlineData(7777UL, 500)]
    public void Every_request_is_a_valid_new_order_or_an_exact_retry(ulong seed, int orders)
    {
        var text = Generator.Generate(seed, orders);
        Assert.DoesNotContain('\r', text);
        Assert.EndsWith("]\n", text);
        var requests = Parse(text);
        Assert.Equal(requests.Length, requests.Select(r => r.RequestId).Distinct().Count());

        Dictionary<string, Checkout> placed = [];
        foreach (var r in requests)
        {
            Assert.All(new[] { r.RequestId, r.OrderId, r.CustomerId, r.PaymentId },
                id => Assert.Matches(@"\A[A-Z0-9-]{1,48}\z", id));
            Assert.Contains(r.Tier, new[] { "Standard", "Gold" });
            Assert.NotNull(r.SubtotalCents);
            Assert.InRange(r.SubtotalCents.Value, 1, 100_000_000);
            // 1 to 100 UTF-16 code units, and nothing the hand-written JSON would have to escape.
            Assert.NotNull(r.CustomerName);
            Assert.InRange(r.CustomerName.Length, 1, 100);
            Assert.DoesNotContain(r.CustomerName, ch => ch is '"' or '\\' || char.IsControl(ch));
            if (placed.TryGetValue(r.OrderId!, out var original))
                Assert.Equal(original with { RequestId = r.RequestId }, r); // Same business payload, new request ID.
            else
            {
                Assert.DoesNotContain(placed.Values, p => p.PaymentId == r.PaymentId);
                placed.Add(r.OrderId!, r);
            }
        }
        Assert.Equal(orders, placed.Count);
    }

    [Theory]
    [InlineData(1UL, Generator.MinOrders)]
    [InlineData(42UL, 100)]
    [InlineData(7777UL, 500)]
    public void Every_defect_variant_has_a_request_that_triggers_it(ulong seed, int orders)
    {
        var requests = Parse(Generator.Generate(seed, orders));
        var placed = requests.DistinctBy(r => r.OrderId).ToArray();
        Assert.True(placed.Length >= 2);                                              // mispost: a second order
        Assert.True(requests.Length > placed.Length);                                 // duplicate: a retry
        Assert.Contains(placed, r => r.Tier == "Gold");                               // no-gold
        Assert.Contains(placed, r => r.Tier == "Gold" && r.SubtotalCents % 20 == 5);  // rounding
        Assert.Contains(placed, r => r.Tier == "Standard");
        Assert.False(FitsWindows1252(placed[2].CustomerName!));                       // garbled-name: order 3
    }

    private static readonly Encoding Windows1252 = GetWindows1252();

    private static Encoding GetWindows1252()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private static bool FitsWindows1252(string text)
    {
        try { Windows1252.GetBytes(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    [Fact]
    public void Names_come_from_their_own_stream_so_every_other_field_is_exactly_as_before()
    {
        // Without its names, seed 42 still gives the exact bytes of sample-100 at eval-v1, whose
        // SHA-256 is pinned here: the main stream draws the same numbers in the same order.
        var withNames = Generator.Generate(42, 100);
        var withoutNames = Regex.Replace(withNames, @", ""customerName"":""[^""]*""", "");
        Assert.Equal("8cb605d54128407a8922e998bd1d88867053e2be387404153279366e6a6b52ab",
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(withoutNames))));

        // Mostly ASCII, some accented names that fit Windows-1252, and order 3's that does not.
        var names = Parse(withNames).DistinctBy(r => r.OrderId).Select(r => r.CustomerName!).ToArray();
        Assert.True(names.Count(n => n.All(char.IsAscii)) > names.Length / 2);
        Assert.Contains(names, n => !n.All(char.IsAscii) && FitsWindows1252(n));
        Assert.Equal(new[] { names[2] }, names.Where(n => !FitsWindows1252(n)));
    }

    [Theory]
    [InlineData(1005, true)]
    [InlineData(1025, true)]
    [InlineData(1045, true)]
    [InlineData(1085, true)]
    [InlineData(1015, false)]
    [InlineData(1000, false)]
    public void Only_subtotals_ending_in_05_25_45_65_or_85_round_differently(long subtotal, bool differs)
    {
        // Why the generator uses those endings: 10% lands on half a cent, and only when the cents
        // below it are even does rounding half to even give a different discount than rounding up.
        var toEven = Math.Round(subtotal / 10m, MidpointRounding.ToEven);
        var up = Math.Round(subtotal / 10m, MidpointRounding.AwayFromZero);
        Assert.Equal(differs, toEven != up);
    }

    [Theory]
    [InlineData(Generator.MinOrders - 1)]
    [InlineData(Generator.MaxOrders + 1)]
    public void Sizes_outside_the_supported_range_are_refused(int orders) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Generator.Generate(42, orders));
}
