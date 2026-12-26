using Shadow.Core;

namespace Shadow.Tests;

// Contract 2.0 on real runs: the cutover in scenarios/cutover.json. Its history has five clean
// rows (one with a half-cent discount, one with a fraction below half a cent, one with a name
// outside Windows-1252) and five dirty ones; the migrator runs as its own process.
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
