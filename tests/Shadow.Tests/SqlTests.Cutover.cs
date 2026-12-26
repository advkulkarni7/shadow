using Shadow.Core;

namespace Shadow.Tests;

// Contract 2.0 on real runs: the cutover in scenarios/cutover.json. Its history has five clean
// rows (one with an older 5% Gold discount, one with a half-cent discount, one with a fraction
// below half a cent, one with a name outside Windows-1252) and five dirty ones; the migrator runs
// as its own process. After the cutover come two new orders, a retry of one, a retry of a
// pre-cutover order and a conflict with one.
public sealed partial class SqlTests
{
    private static readonly string[] DirtyRows = ["ORD-D1", "ORD-D2", "ORD-D4", "ORD-D5", "ord-d3"];

    [Fact]
    public async Task On_cutover_clean_every_clean_row_is_migrated_exactly_and_every_dirty_row_is_listed()
    {
        var result = await Run("clean", "cutover");
        Assert.Equal("Passed", result.Verdict);
        var zero = result.Steps[0];
        Assert.Equal((Checkout.Migration.RequestId, RequestKind.Migration, StepClass.Passed),
            (zero.Request.RequestId, zero.Check.Kind, zero.Check.Classification));
        Assert.Equal(0, zero.Modern.Status); // the migrator's exit code

        // Legacy keeps every history row exactly, fractions of a cent included, and the migration
        // did not touch it.
        Assert.Equal(10, zero.Legacy.State.Orders.Length);
        Assert.Contains(zero.Legacy.State.Captures, c => c is { PaymentId: "PAY-H3", Cents: 9004.5m });
        Assert.Empty(zero.Legacy.ChangedKeys);

        // Modern holds the five clean rows converted, and lists the five dirty ones.
        Assert.Equal(new[] { "ORD-H1", "ORD-H2", "ORD-H3", "ORD-H4", "ORD-H5" }, zero.Modern.State.Orders.Select(o => o.OrderId));
        Assert.Contains(zero.Modern.State.Orders, o => o is { OrderId: "ORD-H3", SubtotalCents: 10005, DiscountCents: 1001 });
        Assert.Contains(zero.Modern.State.Captures, c => c is { PaymentId: "PAY-H3", Cents: 9004 });
        Assert.Contains(zero.Modern.State.Orders, o => o is { OrderId: "ORD-H4", DiscountCents: 123 });
        Assert.Equal(DirtyRows, zero.Modern.State.Exceptions.Select(x => x.LegacyKey));
        Assert.All(zero.Modern.State.Exceptions, x => Assert.False(string.IsNullOrWhiteSpace(x.Reason)));
        Assert.True(zero.Check.StateMatches);
    }

    [Fact]
    public async Task On_cutover_clean_a_pre_cutover_order_retries_with_its_stored_values_and_a_reuse_of_its_id_conflicts()
    {
        var result = await Run("clean", "cutover");
        // The migration claimed both IDs of each of the five migrated orders in modern's idempotency table.
        Assert.Equal(10, result.Steps[0].Modern.ChangedKeys.Count(k => k is { Table: "IdempotencyKeys", Operation: "I" }));

        // REQ-4 retries ORD-H2, whose 5% discount came from an older pricing rule. Both sides answer
        // with the stored values, as the contract expects, not today's 10%.
        var retry = result.Steps.Single(s => s.Request.RequestId == "REQ-4");
        Assert.Equal((RequestKind.Retry, 200, 200, true), (retry.Check.Kind, retry.Legacy.Status, retry.Modern.Status, retry.Check.ReceiptsMatch));
        Assert.Equal(500, retry.Modern.Receipt.GetProperty("discountCents").GetInt64());
        Assert.Empty(retry.Modern.ChangedKeys);

        // REQ-5 reuses migrated ORD-H1's ID with another payment: 409 on both sides, nothing written.
        var conflict = result.Steps.Single(s => s.Request.RequestId == "REQ-5");
        Assert.Equal((RequestKind.Conflict, 409, 409), (conflict.Check.Kind, conflict.Legacy.Status, conflict.Modern.Status));
        Assert.Empty(conflict.Legacy.ChangedKeys);
        Assert.Empty(conflict.Modern.ChangedKeys);
    }

    [Fact]
    public async Task No_backfill_passes_step_0_and_is_caught_at_the_first_retry_of_a_pre_cutover_order_and_at_the_conflict()
    {
        var result = await Run("no-backfill", "cutover");
        var zero = result.Steps[0];
        Assert.Equal(StepClass.Passed, zero.Check.Classification);
        Assert.DoesNotContain(zero.Modern.ChangedKeys, k => k.Table == "IdempotencyKeys");

        // Before REQ-4 every step passes, including the retry of an order placed after the cutover.
        var at = Array.FindIndex(result.Steps, s => s.Request.RequestId == "REQ-4");
        Assert.All(result.Steps[..at], s => Assert.Equal(StepClass.Passed, s.Check.Classification));
        Assert.Equal(StepClass.MigrationRegression, result.Steps[at].Check.Classification);
        Assert.Contains(result.Steps[at].Check.ModernViolations, v => v is { Rule: RuleId.HttpStatus, Expected: "200" });

        var conflict = result.Steps.Single(s => s.Request.RequestId == "REQ-5").Check;
        Assert.Contains(conflict.ModernViolations, v => v is { Rule: RuleId.HttpStatus, Expected: "409" });
        Assert.Equal("Blocked", result.Verdict);
    }

    [Fact]
    public async Task Truncate_cents_is_caught_at_step_0_on_the_half_cent_row_only()
    {
        var result = await Run("truncate-cents", "cutover");
        var zero = result.Steps[0].Check;
        Assert.Equal(StepClass.MigrationRegression, zero.Classification);
        Assert.Equal(new[] { "ORD-H3: expected discountCents 1001, found 1000.", "PAY-H3: expected 9004 cents, found 9005." },
            zero.ModernViolations.Messages());
        Assert.Equal("Blocked", result.Verdict);
    }

    [Fact]
    public async Task Silent_drop_is_caught_at_step_0_once_for_every_dirty_row()
    {
        var result = await Run("silent-drop", "cutover");
        var zero = result.Steps[0];
        Assert.Empty(zero.Modern.State.Exceptions);
        Assert.All(zero.Check.ModernViolations, v => Assert.Equal(RuleId.ExceptionMissing, v.Rule));
        Assert.Equal(DirtyRows, zero.Check.ModernViolations.Select(v => v.Key));
        // Each persists, because the ledger still lacks it at every later step.
        Assert.All(result.Steps[1].Check.ModernViolations, v => Assert.Equal(Violation.Persisting, v.Persistence));
    }

    [Fact]
    public async Task Garbled_name_is_caught_at_step_0_on_the_migrated_name_outside_windows_1252()
    {
        var result = await Run("garbled-name", "cutover");
        var v = Assert.Single(result.Steps[0].Check.ModernViolations);
        Assert.Equal((RuleId.OrderState, "ORD-H5", "customerName", "王芳"), (v.Rule, v.Key, v.Field, v.Expected));
        Assert.NotEqual("王芳", v.Actual);
    }
}
