using Microsoft.Data.SqlClient;
using Shadow.Core;
using Shadow.Runner;
using Shadow.Runner.Adapters;

namespace Shadow.Tests;

// Contract 2.0 on real runs: checkouts whose payment write fails, in scenarios/failures.json.
// The outcome is asserted, never the error text: legacy's insert and modern's capture fail for
// different reasons, and both are a failed payment write.
public sealed partial class SqlTests
{
    [Fact]
    public async Task On_failures_clean_a_failed_checkout_writes_nothing_and_the_same_order_then_succeeds()
    {
        var result = await Run("clean", "failures");
        Assert.Equal("Passed", result.Verdict);
        Assert.Equal(new[] { RequestKind.New, RequestKind.Failed, RequestKind.New, RequestKind.Retry },
            result.Steps.Select(s => s.Check.Kind));

        var failed = result.Steps[1];
        Assert.Equal(Fault.PaymentWriteFails, failed.Request.Fault);
        Assert.All(new[] { failed.Legacy, failed.Modern }, side =>
        {
            Assert.InRange(side.Status, 500, 599);
            Assert.Empty(side.ChangedKeys);
            Assert.DoesNotContain(side.State.Orders, o => o.OrderId == "ORD-B");
        });

        // The same order without the fault is a new order on both sides. Legacy could not have
        // inserted it with the trigger still in place, so the fault ended with its step.
        var again = result.Steps[2];
        Assert.Equal((200, 200), (again.Legacy.Status, again.Modern.Status));
        Assert.Contains(again.Legacy.State.Captures, c => c is { PaymentId: "PAY-B", OrderId: "ORD-B", Cents: 8000 });
        Assert.Contains(again.Modern.State.Captures, c => c is { PaymentId: "PAY-B", OrderId: "ORD-B", Cents: 8000 });
    }

    [Fact]
    public async Task Split_save_is_caught_at_the_failed_checkout_and_the_uncharged_payment_at_the_next_attempt()
    {
        var result = await Run("split-save", "failures");
        Assert.Equal(StepClass.Passed, result.Steps[0].Check.Classification);

        // The failed checkout left the order behind without its payment.
        var failed = result.Steps[1].Check;
        Assert.Equal(new[] { RuleId.OrderState, RuleId.PartialWrite }, failed.ModernViolations.Select(v => v.Rule));
        Assert.All(failed.ModernViolations, v => Assert.Equal(("ORD-B", Violation.New), (v.Key, v.Persistence)));
        Assert.InRange(result.Steps[1].Modern.Status, 500, 599);

        // Sent again, the order is found and answered like a retry: the receipt is right, but PAY-B
        // is never charged.
        var again = result.Steps[2];
        Assert.True(again.Check.ReceiptsMatch);
        var uncharged = Assert.Single(again.Check.ModernViolations);
        Assert.Equal((RuleId.CaptureCount, "PAY-B", "1", "0", Violation.New),
            (uncharged.Rule, uncharged.Key, uncharged.Expected, uncharged.Actual, uncharged.Persistence));
        Assert.Contains(new Allocation("ORD-B", 8000, 8000, 8000, 0), again.Check.ByOrder);
        Assert.Equal("Blocked", result.Verdict);
    }

    [Fact]
    public async Task A_payment_fault_is_a_trigger_that_exists_only_until_it_is_removed()
    {
        await using var legacy = await fixture.Value.CreateAsync(false);
        async Task<int> Triggers()
        {
            await using var db = new SqlConnection(legacy.Connection);
            await db.OpenAsync();
            await using var count = new SqlCommand(
                $"SELECT COUNT(*) FROM sys.triggers WHERE name = N'{Faults.TriggerName}' AND parent_id = OBJECT_ID(N'dbo.Tickets')", db);
            return (int)(await count.ExecuteScalarAsync())!;
        }
        var request = Order with { Fault = Fault.PaymentWriteFails };
        await using (await Faults.InstallAsync(request, (legacy.Connection, new LegacyProjection().Payments)))
            Assert.Equal(1, await Triggers());
        Assert.Equal(0, await Triggers());
        Assert.Null(await Faults.InstallAsync(Order, (legacy.Connection, new LegacyProjection().Payments)));
    }
}
