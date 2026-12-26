using Shadow.Core;

namespace Shadow.Tests;

// Phase 2 on real runs: step classes, New and Persisting, and the run summary.
public sealed partial class SqlTests
{
    [Fact]
    public async Task Mispost_wrong_owner_is_new_then_persisting_and_listed_once()
    {
        var result = await Run("mispost");
        Assert.Equal(new[] { StepClass.Passed, StepClass.MigrationRegression, StepClass.MigrationRegression },
            result.Steps.Select(s => s.Check.Classification));

        const string owner = "Modern|CAPTURE_OWNER|PAY-B|orderId";
        Assert.Equal(Violation.New, Assert.Single(result.Steps[1].Check.ModernViolations, v => v.Fingerprint == owner).Persistence);
        Assert.Equal(Violation.Persisting, Assert.Single(result.Steps[2].Check.ModernViolations, v => v.Fingerprint == owner).Persistence);

        // Two unique issues: the wrong owner, and the insert on ORD-A that only REQ-2 made.
        // Each is its own group here; on a larger scenario the owner group gathers every payment.
        Assert.Equal(2, result.Summary.Issues.Length);
        Assert.Equal(new[] { "Modern|CAPTURE_OWNER|orderId", "Modern|UNEXPECTED_CHANGE|Captures" },
            result.Summary.Groups.Select(g => g.Id));
        Assert.Equal(new[] { "PAY-B" }, result.Summary.Groups[0].Keys);
        var issue = Assert.Single(result.Summary.Issues, i => i.Fingerprint == owner);
        Assert.Equal(("REQ-2", "REQ-3", 2), (issue.FirstStep, issue.LastStep, issue.StepCount));
        Assert.Equal(("ORD-B", "ORD-A"), (issue.Expected, issue.Actual));
        Assert.Contains(result.Summary.Issues, i => i is { Rule: RuleId.UnexpectedChange, FirstStep: "REQ-2", StepCount: 1 });

        // Totals match, but the allocation does not.
        Assert.Equal(new[] { "ORD-A", "ORD-B" }, result.Summary.AffectedOrders);
        Assert.Equal(new[] { new Allocation("ORD-A", 12500, 12500, 25000), new Allocation("ORD-B", 12500, 12500, 0) },
            result.Summary.CentsByOrder);
        Assert.Equal(25000, result.Summary.CentsByOrder.Sum(x => x.Modern));
        Assert.Equal(2, result.Summary.StepsByClassification[StepClass.MigrationRegression]);
        Assert.Empty(result.Summary.LegacyDefectsFixed);
    }

    [Theory]
    [InlineData("clean", "checkout", null, null)]
    [InlineData("clean", "gold", null, null)]
    [InlineData("mispost", "checkout", "REQ-2", RuleId.CaptureOwner)]
    [InlineData("duplicate", "checkout", "REQ-3", RuleId.CaptureCount)]
    [InlineData("rounding", "gold", "REQ-4", RuleId.CaptureAmount)]
    [InlineData("no-gold", "gold", "REQ-4", RuleId.OrderState)]
    [InlineData("missing-field", "checkout", "REQ-1", RuleId.ReceiptContract)]
    public async Task Each_variant_is_first_flagged_at_the_request_that_triggers_it(
        string variant, string scenario, string? first, string? rule)
    {
        var result = await Run(variant, scenario);
        if (first is null)
        {
            Assert.Equal("Passed", result.Verdict);
            Assert.Empty(result.Summary.Issues);
            Assert.All(result.Steps, s => Assert.Equal(StepClass.Passed, s.Check.Classification));
            return;
        }
        var index = Array.FindIndex(result.Steps, s => s.Request.RequestId == first);
        Assert.All(result.Steps[..index], s => Assert.Equal(StepClass.Passed, s.Check.Classification));
        Assert.Equal(StepClass.MigrationRegression, result.Steps[index].Check.Classification);
        // Issues are listed in order of first appearance, so none started before the trigger.
        Assert.Equal(first, result.Summary.Issues[0].FirstStep);
        Assert.Contains(result.Summary.Issues, i => i.Rule == rule && i.FirstStep == first);
        Assert.All(result.Summary.Issues, i => Assert.Equal(Side.Modern, i.Side));
        Assert.Equal("Blocked", result.Verdict);
    }
}
