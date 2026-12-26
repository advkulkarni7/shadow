using Shadow.Core;

namespace Shadow.Tests;

// Contract 2.0 on real runs: customer names in scenarios/names.json.
public sealed partial class SqlTests
{
    [Fact]
    public async Task On_names_clean_stores_and_returns_every_name_exactly_as_sent()
    {
        var result = await Run("clean", "names");
        Assert.Equal("Passed", result.Verdict);
        foreach (var step in result.Steps)
        {
            var sent = step.Request.CustomerName;
            foreach (var side in new[] { step.Legacy, step.Modern })
            {
                Assert.Equal(sent, side.State.Orders.Single(o => o.OrderId == step.Request.OrderId).CustomerName);
                Assert.Equal(sent, side.Receipt.GetProperty("customerName").GetString());
            }
        }
        // The scenario has what it claims: both length limits, spaces, a combining accent and names outside Windows-1252.
        var names = result.Steps.Select(s => s.Request.CustomerName!).ToArray();
        Assert.Contains(names, n => n.Length == 1);
        Assert.Contains(names, n => n.Length == 100 && Windows1252.Fits(n));
        Assert.Contains(names, n => n.Length == 100 && !Windows1252.Fits(n));
        Assert.Contains(names, n => n.StartsWith(' ') && n.EndsWith(' '));
        Assert.Contains(names, n => n.Contains('\u0301'));
    }

    [Fact]
    public async Task Garbled_name_is_first_flagged_at_the_first_name_outside_windows_1252()
    {
        var result = await Run("garbled-name", "names");
        var at = Array.FindIndex(result.Steps, s => !Windows1252.Fits(s.Request.CustomerName!));
        Assert.Equal("REQ-7", result.Steps[at].Request.RequestId);
        // Every name that fits the code page was stored exactly.
        Assert.All(result.Steps[..at], s => Assert.Equal(StepClass.Passed, s.Check.Classification));

        // The stored name differs from the one sent. Whatever the first reply showed, the ledger is wrong.
        var step = result.Steps[at];
        var v = Assert.Single(step.Check.ModernViolations);
        Assert.Equal((RuleId.OrderState, "ORD-G", "customerName", Violation.New), (v.Rule, v.Key, v.Field, v.Persistence));
        Assert.Equal(step.Request.CustomerName, v.Expected);
        Assert.NotEqual(step.Request.CustomerName, step.Modern.State.Orders.Single(o => o.OrderId == "ORD-G").CustomerName);
        Assert.Equal("Blocked", result.Verdict);
    }
}
