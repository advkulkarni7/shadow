using System.Text.Json;
using Shadow.Core;
using Shadow.Runner;

namespace Shadow.Tests;

public sealed class ClassifierTests
{
    private static Violation Owner(string side, string actual = "ORD-A") =>
        new(side, RuleId.CaptureOwner, "PAY-B", "orderId", "ORD-B", actual,
            $"PAY-B: expected owner ORD-B, found {actual}.", ["ORD-B", actual]);

    private static Assessment Check(bool legacyViolates = false, bool modernViolates = false,
        bool legacyReplied = true, bool modernReplied = true, bool? receiptsMatch = true, bool stateMatches = true,
        Allocation[]? byOrder = null) =>
        new(RequestKind.New, receiptsMatch, stateMatches, byOrder ?? [], legacyReplied, modernReplied,
            legacyViolates ? [Owner(Side.Legacy)] : [], modernViolates ? [Owner(Side.Modern)] : [], [], []);

    [Theory]
    // Both sides satisfy the contract and match.
    [InlineData(false, false, true, true, true, true, StepClass.Passed, "Passed")]
    [InlineData(false, true, true, true, false, false, StepClass.MigrationRegression, "Blocked")]
    [InlineData(true, false, true, true, false, false, StepClass.LegacyDefectFixed, "Passed")]
    [InlineData(true, true, true, true, true, true, StepClass.SharedViolation, "Blocked")]
    // A lost reply with a correct ledger: missing evidence.
    [InlineData(false, false, true, false, null, true, StepClass.Inconclusive, "Inconclusive")]
    [InlineData(false, false, false, true, null, true, StepClass.Inconclusive, "Inconclusive")]
    // Legacy is wrong but modern's reply was lost, so modern cannot be called fixed.
    [InlineData(true, false, true, false, null, false, StepClass.Inconclusive, "Inconclusive")]
    // A proven modern violation blocks even when legacy's reply was lost.
    [InlineData(false, true, false, true, null, false, StepClass.MigrationRegression, "Blocked")]
    public void Each_step_gets_one_classification_and_verdict(bool legacyViolates, bool modernViolates,
        bool legacyReplied, bool modernReplied, bool? receiptsMatch, bool stateMatches, string classification, string verdict)
    {
        var check = Check(legacyViolates, modernViolates, legacyReplied, modernReplied, receiptsMatch, stateMatches);
        Assert.Equal(classification, check.Classification);
        Assert.Equal(verdict, check.Verdict);
    }

    [Fact]
    public void A_difference_that_no_rule_explains_needs_review_and_blocks()
    {
        // Today's contract fixes every field exactly, so two compliant sides can't differ.
        // This guards the classifier for when a rule allows more than one correct answer.
        var receipts = Check(receiptsMatch: false);
        var ledgers = Check(stateMatches: false);
        Assert.Equal(StepClass.NeedsReview, receipts.Classification);
        Assert.Equal(StepClass.NeedsReview, ledgers.Classification);
        Assert.Equal("Blocked", receipts.Verdict);
        Assert.Equal("Blocked", Experiment.RunVerdict([Check().Verdict, ledgers.Verdict]));
    }

    [Theory]
    [InlineData(new[] { StepClass.Passed, StepClass.Passed }, "Passed")]
    [InlineData(new[] { StepClass.Passed, StepClass.LegacyDefectFixed }, "Passed")]
    [InlineData(new[] { StepClass.LegacyDefectFixed, StepClass.Inconclusive }, "Inconclusive")]
    [InlineData(new[] { StepClass.Inconclusive, StepClass.MigrationRegression }, "Blocked")]
    [InlineData(new[] { StepClass.Passed, StepClass.SharedViolation }, "Blocked")]
    [InlineData(new[] { StepClass.Inconclusive, StepClass.NeedsReview }, "Blocked")]
    public void The_run_verdict_follows_the_step_classes(string[] classes, string run) =>
        Assert.Equal(run, Experiment.RunVerdict(classes.Select(Classifier.VerdictOf).ToArray()));

    [Fact]
    public void The_fingerprint_is_side_rule_key_and_field()
    {
        Assert.Equal("Modern|CAPTURE_OWNER|PAY-B|orderId", Owner(Side.Modern).Fingerprint);
        Assert.Equal(Owner(Side.Modern).Fingerprint, Owner(Side.Modern, actual: "ORD-C").Fingerprint);
        Assert.NotEqual(Owner(Side.Modern).Fingerprint, Owner(Side.Legacy).Fingerprint);
    }

    [Fact]
    public void A_violation_is_new_then_persisting_and_new_again_after_a_gap()
    {
        var first = Classifier.Track(Check(modernViolates: true), null);
        // Same fingerprint, different actual value: still the same issue.
        var second = Classifier.Track(Check() with { ModernViolations = [Owner(Side.Modern, actual: "ORD-C")] }, first);
        var clean = Classifier.Track(Check(), second);
        var again = Classifier.Track(Check(modernViolates: true), clean);
        Assert.Equal(Violation.New, first.ModernViolations[0].Persistence);
        Assert.Equal(Violation.Persisting, second.ModernViolations[0].Persistence);
        Assert.Equal(Violation.New, again.ModernViolations[0].Persistence);
    }

    private static Violation Inserted(string owner = "ORD-A") =>
        new(Side.Modern, RuleId.UnexpectedChange, owner, "Captures", "I none -> ORD-B", $"I none -> {owner}",
            $"Unexpected I on Captures, owner none -> {owner}.", [owner]);

    [Fact]
    public void An_unexpected_insert_at_two_consecutive_steps_is_new_both_times()
    {
        // Same order, same table, so the same fingerprint, but each insert is a separate write.
        var first = Classifier.Track(Check() with { ModernViolations = [Inserted()] }, null);
        var second = Classifier.Track(Check() with { ModernViolations = [Inserted()] }, first);
        Assert.Equal(first.ModernViolations[0].Fingerprint, second.ModernViolations[0].Fingerprint);
        Assert.Equal(Violation.New, first.ModernViolations[0].Persistence);
        Assert.Equal(Violation.New, second.ModernViolations[0].Persistence);
    }

    [Theory]
    // Events: the reply and the writes of one step.
    [InlineData(RuleId.HttpStatus, Violation.New)]
    [InlineData(RuleId.ReceiptContract, Violation.New)]
    [InlineData(RuleId.ReceiptMetadata, Violation.New)]
    [InlineData(RuleId.RetryWrote, Violation.New)]
    [InlineData(RuleId.UnexpectedChange, Violation.New)]
    // Ledger state, which carries over from step to step.
    [InlineData(RuleId.OrderState, Violation.Persisting)]
    [InlineData(RuleId.CaptureOwner, Violation.Persisting)]
    [InlineData(RuleId.CaptureCount, Violation.Persisting)]
    [InlineData(RuleId.CaptureAmount, Violation.Persisting)]
    [InlineData(RuleId.UnexpectedCapture, Violation.Persisting)]
    public void Only_ledger_state_rules_can_persist(string rule, string atTheNextStep)
    {
        var v = new Violation(Side.Modern, rule, "ORD-B", "field", "x", "y", "message", ["ORD-B"]);
        var first = Classifier.Track(Check() with { ModernViolations = [v] }, null);
        var next = Classifier.Track(Check() with { ModernViolations = [v] }, first);
        Assert.Equal(Violation.New, first.ModernViolations[0].Persistence);
        Assert.Equal(atTheNextStep, next.ModernViolations[0].Persistence);
    }

    [Fact]
    public void Persistence_is_tracked_per_side()
    {
        var first = Classifier.Track(Check(modernViolates: true), null);
        var second = Classifier.Track(Check(legacyViolates: true, modernViolates: true), first);
        Assert.Equal(Violation.New, second.LegacyViolations[0].Persistence);
        Assert.Equal(Violation.Persisting, second.ModernViolations[0].Persistence);
    }

    private static readonly Observation Seen =
        new(200, "{}", JsonSerializer.SerializeToElement(new { }), null, State.Empty, 0, 0, []);

    private static Step At(string requestId, Assessment check) =>
        new(new Checkout(requestId, "ORD-B", "CUS-B", "PAY-B", "Standard", 12500, "Ben Smith"), Seen, Seen, check);

    [Fact]
    public void The_summary_lists_each_issue_once_with_where_it_was_seen()
    {
        Allocation[] final = [new("ORD-A", 12500, 12500, 12500, 25000), new("ORD-B", 12500, 12500, 12500, 0)];
        var steps = new[]
        {
            At("REQ-1", Check()),
            At("REQ-2", Check(modernViolates: true, receiptsMatch: true, stateMatches: false)),
            At("REQ-3", Check(modernViolates: true, receiptsMatch: true, stateMatches: false, byOrder: final)),
            At("REQ-4", Check(legacyViolates: true, stateMatches: false, byOrder: final))
        };
        var summary = Classifier.Summarize(steps);

        Assert.Equal(2, summary.Issues.Length);
        var modern = summary.Issues[0];
        Assert.Equal(("Modern|CAPTURE_OWNER|PAY-B|orderId", "REQ-2", "REQ-3", 2),
            (modern.Fingerprint, modern.FirstStep, modern.LastStep, modern.StepCount));
        Assert.Equal(new[] { "ORD-A", "ORD-B" }, modern.Orders);
        Assert.Equal(("Legacy", "REQ-4", 1), (summary.Issues[1].Side, summary.Issues[1].FirstStep, summary.Issues[1].StepCount));
        Assert.Equal(new[] { "Legacy|CAPTURE_OWNER|PAY-B|orderId" }, summary.LegacyDefectsFixed);
        Assert.Equal(new[] { "ORD-A", "ORD-B" }, summary.AffectedOrders);
        Assert.Equal(final, summary.CentsByOrder);
        Assert.Equal(new CentsTotals(25000, 25000, 25000, 25000), summary.CentsTotals);
        Assert.Equal(1, summary.StepsByClassification[StepClass.Passed]);
        Assert.Equal(2, summary.StepsByClassification[StepClass.MigrationRegression]);
        Assert.Equal(1, summary.StepsByClassification[StepClass.LegacyDefectFixed]);
        Assert.Equal(StepClass.All, summary.StepsByClassification.Keys);
    }

    [Fact]
    public void Issues_with_the_same_side_rule_and_field_form_one_group()
    {
        static Violation OwnerOf(string payment, string order) =>
            new(Side.Modern, RuleId.CaptureOwner, payment, "orderId", order, "ORD-A",
                $"{payment}: expected owner {order}, found ORD-A.", [order, "ORD-A"]);
        var steps = new[]
        {
            At("REQ-1", Check()),
            At("REQ-2", Check() with { ModernViolations = [OwnerOf("PAY-B", "ORD-B"), Inserted()] }),
            At("REQ-3", Check() with { ModernViolations = [OwnerOf("PAY-B", "ORD-B"), OwnerOf("PAY-C", "ORD-C"), Inserted()] })
        };
        var summary = Classifier.Summarize(steps);

        // Three issues by key, but only two defects.
        Assert.Equal(3, summary.Issues.Length);
        Assert.Equal(2, summary.Groups.Length);
        var owner = summary.Groups[0];
        Assert.Equal(("Modern|CAPTURE_OWNER|orderId", 2, "REQ-2"), (owner.Id, owner.IssueCount, owner.FirstStep));
        Assert.Equal(new[] { "PAY-B", "PAY-C" }, owner.Keys);
        Assert.Equal("PAY-B: expected owner ORD-B, found ORD-A.", owner.Example);
        var insert = summary.Groups[1];
        Assert.Equal(("Modern|UNEXPECTED_CHANGE|Captures", 1, "REQ-2"), (insert.Id, insert.IssueCount, insert.FirstStep));
        Assert.Equal(new[] { "ORD-A" }, insert.Keys);
        Assert.All(summary.Issues, i => Assert.Contains(summary.Groups, g => g.Id == i.Group));
    }
}
