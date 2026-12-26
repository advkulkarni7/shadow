using Shadow.Core;
using Shadow.Runner;

namespace Shadow.Tests;

// Phase 2 on real runs: step classes, New and Persisting, and the run summary.
public sealed partial class SqlTests
{
    [Fact]
    public async Task Mispost_wrong_owner_is_new_then_persisting_and_listed_once()
    {
        var result = await Run("mispost");
        Assert.Equal(new[] { "receiptId", "processedAtUtc" }, result.IgnoredReceiptFields);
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
        Assert.Equal(new[] { new Allocation("ORD-A", 12500, 12500, 12500, 25000), new Allocation("ORD-B", 12500, 12500, 12500, 0) },
            result.Summary.CentsByOrder);
        Assert.Equal(new CentsTotals(25000, 25000, 25000, 25000), result.Summary.CentsTotals);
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
    [InlineData("zero-subtotal", "checkout", null, null)]
    [InlineData("zero-subtotal", "gold", null, null)]
    // On rejects.json, worked out by hand from the scenario: REQ-1 to REQ-4 are new orders, REQ-5 to
    // REQ-10 invalid, REQ-11 and REQ-12 conflicts and REQ-13 an exact retry of REQ-1. No Gold
    // subtotal there ends in a half cent, so rounding never triggers.
    [InlineData("clean", "rejects", null, null)]
    [InlineData("mispost", "rejects", "REQ-2", RuleId.CaptureOwner)]
    [InlineData("duplicate", "rejects", "REQ-13", RuleId.CaptureCount)]
    [InlineData("rounding", "rejects", null, null)]
    [InlineData("no-gold", "rejects", "REQ-2", RuleId.OrderState)]
    [InlineData("missing-field", "rejects", "REQ-1", RuleId.ReceiptContract)]
    [InlineData("zero-subtotal", "rejects", "REQ-6", RuleId.RejectedWrote)]
    // Every name in checkout, gold and rejects fits Windows-1252. In names.json, REQ-1 to REQ-6 do,
    // and REQ-7 is the first that does not.
    [InlineData("garbled-name", "checkout", null, null)]
    [InlineData("garbled-name", "gold", null, null)]
    [InlineData("garbled-name", "rejects", null, null)]
    [InlineData("clean", "names", null, null)]
    [InlineData("garbled-name", "names", "REQ-7", RuleId.OrderState)]
    // On failures.json: REQ-1 is a new order, REQ-2 a new order whose payment write fails, REQ-3
    // the same order again without the fault, and REQ-4 its exact retry. It has no Gold order, no
    // zero subtotal and only ASCII names. split-save matters only where a payment write fails.
    [InlineData("clean", "failures", null, null)]
    [InlineData("mispost", "failures", "REQ-3", RuleId.CaptureOwner)]
    [InlineData("duplicate", "failures", "REQ-4", RuleId.CaptureCount)]
    [InlineData("rounding", "failures", null, null)]
    [InlineData("no-gold", "failures", null, null)]
    [InlineData("missing-field", "failures", "REQ-1", RuleId.ReceiptContract)]
    [InlineData("zero-subtotal", "failures", null, null)]
    [InlineData("garbled-name", "failures", null, null)]
    [InlineData("split-save", "failures", "REQ-2", RuleId.PartialWrite)]
    [InlineData("split-save", "checkout", null, null)]
    [InlineData("split-save", "gold", null, null)]
    [InlineData("split-save", "rejects", null, null)]
    [InlineData("split-save", "names", null, null)]
    // On cutover.json, step 0 (MIGRATION) migrates the history; then REQ-1 and REQ-2 are new
    // orders (REQ-2 Gold with a half-cent discount) and REQ-3 retries REQ-1. mispost sends REQ-1's
    // payment to the earliest order by code, a migrated one. The migration variants act at step 0.
    [InlineData("clean", "cutover", null, null)]
    [InlineData("mispost", "cutover", "REQ-1", RuleId.CaptureOwner)]
    [InlineData("duplicate", "cutover", "REQ-3", RuleId.CaptureCount)]
    [InlineData("rounding", "cutover", "REQ-2", RuleId.CaptureAmount)]
    [InlineData("no-gold", "cutover", "REQ-2", RuleId.OrderState)]
    [InlineData("missing-field", "cutover", "REQ-1", RuleId.ReceiptContract)]
    [InlineData("zero-subtotal", "cutover", null, null)]
    [InlineData("split-save", "cutover", null, null)]
    [InlineData("truncate-cents", "cutover", "MIGRATION", RuleId.OrderState)]
    [InlineData("silent-drop", "cutover", "MIGRATION", RuleId.ExceptionMissing)]
    [InlineData("garbled-name", "cutover", "MIGRATION", RuleId.OrderState)]
    // no-backfill passes step 0; REQ-4 is the first retry of a pre-cutover order.
    [InlineData("no-backfill", "cutover", "REQ-4", RuleId.HttpStatus)]
    [InlineData("no-backfill", "checkout", null, null)]
    [InlineData("no-backfill", "failures", null, null)]
    // Without a history there is no migration, so the migration variants pass.
    [InlineData("truncate-cents", "checkout", null, null)]
    [InlineData("silent-drop", "failures", null, null)]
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

    // The first step that can trigger each variant, worked out from the scenario alone and from how
    // each variant is built, never from Shadow's output. MIGRATION is step 0, which only a history has.
    private static string? FirstTrigger(string variant, Scenario scenario)
    {
        var clean = scenario.History.Where(h => Migration.Problem(h) is null).ToArray();
        var atMigration = variant switch
        {
            "truncate-cents" => clean.Any(h => h.Discount * 100m % 1 >= 0.5m),           // It cuts the half cent off.
            "silent-drop" => scenario.History.Any(h => Migration.Problem(h) is not null),   // It drops a dirty row.
            "garbled-name" => clean.Any(h => !Windows1252.Fits(h.CustomerName)),          // Its varchar column loses the name.
            _ => false
        };
        if (atMigration) return Checkout.Migration.RequestId;

        // Kinds as the contract defines them, from the request and the orders accepted before it.
        static Checkout Payload(Checkout r) => r with { RequestId = "", Fault = null };
        var accepted = clean.ToDictionary(h => h.OrderId,
            h => new Checkout("", h.OrderId, h.CustomerId, h.PaymentId, h.Tier, (long)(h.Subtotal * 100m), h.CustomerName));
        var payments = accepted.Values.Select(c => c.PaymentId!).ToHashSet();
        var migrated = clean.Where(h => h.Discount * 100m % 1 == 0).SelectMany(h => new[] { h.OrderId, h.PaymentId }).ToHashSet();
        foreach (var r in scenario.Requests)
        {
            var valid = Validation.Problem(r) is null;
            var known = valid ? accepted.GetValueOrDefault(r.OrderId!) : null;
            var isNew = valid && known is null && !payments.Contains(r.PaymentId!) && r.Fault is null;
            var failed = valid && known is null && !payments.Contains(r.PaymentId!) && r.Fault is not null;
            var retry = known is not null && known == Payload(r);
            var triggers = variant switch
            {
                "mispost" => isNew && accepted.Count > 0,        // Its capture goes to the earliest order already there.
                "duplicate" => retry,                             // A retry writes another capture.
                "no-gold" => isNew && r.Tier == "Gold" && r.SubtotalCents >= 5,
                "rounding" => isNew && r.Tier == "Gold" && r.SubtotalCents % 20 == 5,
                "missing-field" => isNew || retry,               // Every receipt lacks customerId.
                "zero-subtotal" => r.SubtotalCents == 0 && Validation.Problem(r with { SubtotalCents = 1 }) is null,
                "garbled-name" => isNew && !Windows1252.Fits(r.CustomerName!),
                "split-save" => failed,                           // The order is saved before the payment fails.
                "no-backfill" => valid && (migrated.Contains(r.OrderId!) || migrated.Contains(r.PaymentId!)), // No idempotency row.
                _ => false
            };
            if (triggers) return r.RequestId;
            if (isNew)
            {
                accepted.Add(r.OrderId!, Payload(r));
                payments.Add(r.PaymentId!);
            }
        }
        return null;
    }

    [Theory]
    [InlineData("clean")]
    [InlineData("mispost")]
    [InlineData("duplicate")]
    [InlineData("rounding")]
    [InlineData("no-gold")]
    [InlineData("missing-field")]
    [InlineData("zero-subtotal")]
    [InlineData("garbled-name")]
    [InlineData("split-save")]
    [InlineData("truncate-cents")]
    [InlineData("silent-drop")]
    [InlineData("no-backfill")]
    public async Task On_sample_100_clean_passes_and_each_variant_is_first_flagged_at_its_trigger(string variant)
    {
        var scenario = Load("sample-100");
        var report = await Experiment.RunAsync(fixture.Value, "sample-100", variant);
        Assert.Null(report.Error);
        Assert.Null(report.Stopped);
        Assert.Equal(scenario.Requests.Length + 1, report.Steps.Length);
        Assert.All(report.Steps, s => Assert.Empty(s.Check.LegacyViolations));

        var first = FirstTrigger(variant, scenario);
        if (first is null)
        {
            Assert.Equal("Passed", report.Verdict);
            Assert.Empty(report.Summary.Groups);
            return;
        }
        var index = Array.FindIndex(report.Steps, s => s.Request.RequestId == first);
        Assert.All(report.Steps[..index], s => Assert.Equal(StepClass.Passed, s.Check.Classification));
        Assert.Equal(StepClass.MigrationRegression, report.Steps[index].Check.Classification);
        // Groups are in order of first appearance, so no group started before the trigger.
        Assert.Equal(first, report.Summary.Groups[0].FirstStep);
        Assert.Equal("Blocked", report.Verdict);
    }
}
