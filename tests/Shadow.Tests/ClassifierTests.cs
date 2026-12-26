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
        new(receiptsMatch, stateMatches, byOrder ?? [], legacyReplied, modernReplied,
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
        new(new Checkout(requestId, "ORD-B", "CUS-B", "PAY-B", "Standard", 12500), Seen, Seen, check);

    [Fact]
    public void The_summary_lists_each_issue_once_with_where_it_was_seen()
    {
        Allocation[] final = [new("ORD-A", 12500, 12500, 25000), new("ORD-B", 12500, 12500, 0)];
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
        Assert.Equal(1, summary.StepsByClassification[StepClass.Passed]);
        Assert.Equal(2, summary.StepsByClassification[StepClass.MigrationRegression]);
        Assert.Equal(1, summary.StepsByClassification[StepClass.LegacyDefectFixed]);
        Assert.Equal(StepClass.All, summary.StepsByClassification.Keys);
    }
}
