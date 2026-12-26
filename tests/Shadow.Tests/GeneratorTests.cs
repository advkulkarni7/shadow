using System.Text;
using Shadow.Core;
using Shadow.Runner;

namespace Shadow.Tests;

public sealed class GeneratorTests
{
    [Fact]
    public void The_same_seed_gives_the_same_bytes_and_another_seed_does_not()
    {
        Assert.Equal(Generator.Generate(42, 100, 30), Generator.Generate(42, 100, 30));
        Assert.NotEqual(Generator.Generate(42, 100, 30), Generator.Generate(43, 100, 30));
    }

    [Fact]
    public void The_committed_sample_100_is_exactly_what_seed_42_generates()
    {
        // Pins the bytes across machines and .NET versions: CI regenerates and compares. The V1
        // file, without history, stays at the eval-v1 tag.
        var file = Path.Combine(Lab.FindRoot(), "scenarios", "sample-100.json");
        Assert.Equal(Encoding.UTF8.GetBytes(Generator.Generate(42, 100, 30)), File.ReadAllBytes(file));
    }

    public static TheoryData<ulong, int, int> Sizes => new()
    {
        { 1UL, Generator.MinOrders, Generator.MinHistory },
        { 42UL, 100, 30 },
        { 7777UL, 500, 80 },
    };

    // The kinds of a generated scenario, worked out here from the contract's definitions, not by Rules.
    private sealed record Kinds(List<Checkout> New, List<Checkout> Retries, List<Checkout> Conflicts,
        List<Checkout> Failed, List<Checkout> Invalid);

    private static Kinds Classify(Scenario scenario)
    {
        var kinds = new Kinds([], [], [], [], []);
        static Checkout Payload(Checkout r) => r with { RequestId = "", Fault = null };
        var accepted = scenario.History.Where(h => Migration.Problem(h) is null).ToDictionary(h => h.OrderId,
            h => new Checkout("", h.OrderId, h.CustomerId, h.PaymentId, h.Tier, (long)(h.Subtotal * 100m), h.CustomerName));
        var payments = accepted.Values.Select(c => c.PaymentId!).ToHashSet();
        foreach (var r in scenario.Requests)
        {
            if (Validation.Problem(r) is not null) kinds.Invalid.Add(r);
            else if (!accepted.TryGetValue(r.OrderId!, out var known) && !payments.Contains(r.PaymentId!))
            {
                if (r.Fault is not null) kinds.Failed.Add(r);
                else
                {
                    kinds.New.Add(r);
                    accepted.Add(r.OrderId!, Payload(r));
                    payments.Add(r.PaymentId!);
                }
            }
            else if (known is not null && known == Payload(r)) kinds.Retries.Add(r);
            else kinds.Conflicts.Add(r);
        }
        return kinds;
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Every_request_is_one_of_the_five_kinds_and_every_failed_attempt_later_succeeds(ulong seed, int orders, int history)
    {
        var text = Generator.Generate(seed, orders, history);
        Assert.DoesNotContain('\r', text);
        Assert.EndsWith("}\n", text);
        // Reading it checks the file's own rules: unique request IDs, history that fits legacy's
        // table, and requests that reuse only clean history rows in whole cents.
        var scenario = Scenarios.Read(text);
        Assert.Equal(history, scenario.History.Length);
        Assert.All(scenario.Requests.Select(r => r.CustomerName ?? "").Concat(scenario.History.Select(h => h.CustomerName)),
            name => Assert.DoesNotContain(name, ch => ch is '"' or '\\' || char.IsControl(ch)));

        var kinds = Classify(scenario);
        Assert.Equal(orders, kinds.New.Count);
        Assert.NotEmpty(kinds.Retries);
        Assert.NotEmpty(kinds.Conflicts);
        Assert.NotEmpty(kinds.Failed);
        Assert.NotEmpty(kinds.Invalid);
        var requests = scenario.Requests.ToList();
        foreach (var failed in kinds.Failed)
            Assert.Contains(kinds.New, r => r.OrderId == failed.OrderId && requests.IndexOf(r) > requests.IndexOf(failed));
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Every_defect_variant_has_a_request_or_a_history_row_that_triggers_it(ulong seed, int orders, int history)
    {
        var scenario = Scenarios.Read(Generator.Generate(seed, orders, history));
        var kinds = Classify(scenario);
        var clean = scenario.History.Where(h => Migration.Problem(h) is null).ToArray();
        var reusable = clean.Where(h => h.Discount * 100m % 1 == 0).Select(h => h.OrderId).ToHashSet();

        Assert.NotEmpty(clean);                                                            // mispost: an order exists before the first new one
        Assert.NotEmpty(kinds.Retries);                                                    // duplicate
        Assert.Contains(kinds.New, r => r.Tier == "Gold");                                 // no-gold
        Assert.Contains(kinds.New, r => r.Tier == "Gold" && r.SubtotalCents % 20 == 5);    // rounding
        Assert.NotEmpty(kinds.New);                                                        // missing-field
        Assert.Contains(scenario.Requests, r => r.SubtotalCents == 0 && Validation.Problem(r with { SubtotalCents = 1 }) is null); // zero-subtotal
        Assert.Contains(clean, h => !Windows1252.Fits(h.CustomerName));                    // garbled-name at step 0
        Assert.Contains(kinds.New, r => !Windows1252.Fits(r.CustomerName!));               // and live
        Assert.NotEmpty(kinds.Failed);                                                     // split-save
        Assert.Contains(clean, h => h.Discount * 100m % 1 >= 0.5m);                        // truncate-cents
        Assert.Equal(5, scenario.History.Skip(3).Take(5).Count(h => Migration.Problem(h) is not null)); // silent-drop
        Assert.Contains(kinds.Retries.Concat(kinds.Conflicts), r => reusable.Contains(r.OrderId!));     // no-backfill

        // The dirty rows cover every kind: a wrong payment, no customer, an old order ID, zero and negative amounts.
        Assert.Contains(scenario.History, h => h.Paid != h.Subtotal - h.Discount);
        Assert.Contains(scenario.History, h => h.CustomerId == "");
        Assert.Contains(scenario.History, h => h.OrderId != h.OrderId.ToUpperInvariant());
        Assert.Contains(scenario.History, h => h.Subtotal == 0);
        Assert.Contains(scenario.History, h => h.Subtotal < 0);
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void New_orders_reach_the_validation_limits_and_names_are_mostly_ascii(ulong seed, int orders, int history)
    {
        var kinds = Classify(Scenarios.Read(Generator.Generate(seed, orders, history)));
        Assert.Contains(kinds.New, r => r.SubtotalCents == 1);
        Assert.Contains(kinds.New, r => r is { OrderId.Length: 48, PaymentId.Length: 48, CustomerId.Length: 48 });
        Assert.Contains(kinds.New, r => r.CustomerName!.Length == 1);
        Assert.Contains(kinds.New, r => r.CustomerName!.Length == 100);
        var names = kinds.New.Select(r => r.CustomerName!).ToArray();
        Assert.True(names.Count(n => n.All(char.IsAscii)) > names.Length / 2);
        if (orders >= 100) Assert.Contains(names, n => !n.All(char.IsAscii) && Windows1252.Fits(n));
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
    [InlineData(Generator.MinOrders - 1, 30)]
    [InlineData(Generator.MaxOrders + 1, 30)]
    [InlineData(100, Generator.MinHistory - 1)]
    [InlineData(100, Generator.MaxHistory + 1)]
    public void Sizes_outside_the_supported_range_are_refused(int orders, int history) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Generator.Generate(42, orders, history));
}
