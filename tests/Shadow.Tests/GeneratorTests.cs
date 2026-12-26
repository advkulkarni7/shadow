using System.Text;
using System.Text.Json;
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
