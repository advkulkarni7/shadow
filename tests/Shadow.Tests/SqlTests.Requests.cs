using Shadow.Core;

namespace Shadow.Tests;

// Contract 2.0 on real runs: invalid and conflicting requests in scenarios/rejects.json.
public sealed partial class SqlTests
{
    // The kinds of rejects.json, worked out by hand from the scenario.
    private static readonly string[] RejectsKinds =
    [
        RequestKind.New, RequestKind.New, RequestKind.New, RequestKind.New,
        RequestKind.Invalid, RequestKind.Invalid, RequestKind.Invalid, RequestKind.Invalid, RequestKind.Invalid, RequestKind.Invalid,
        RequestKind.Conflict, RequestKind.Conflict, RequestKind.Retry,
        RequestKind.Invalid, RequestKind.Invalid, RequestKind.New, RequestKind.New
    ];

    [Fact]
    public async Task On_rejects_clean_refuses_each_invalid_or_conflicting_request_and_writes_nothing()
    {
        var result = await Run("clean", "rejects");
        Assert.Equal("Passed", result.Verdict);
        Assert.Equal(RejectsKinds, result.Steps.Select(s => s.Check.Kind));
        foreach (var step in result.Steps)
        {
            var status = step.Check.Kind switch { RequestKind.Invalid => 400, RequestKind.Conflict => 409, _ => 200 };
            Assert.Equal((status, status), (step.Legacy.Status, step.Modern.Status));
            if (step.Check.Kind != RequestKind.New)
            {
                Assert.Empty(step.Legacy.ChangedKeys);
                Assert.Empty(step.Modern.ChangedKeys);
            }
        }
        // The boundary orders were accepted: subtotals of 1 and 100,000,000, 48-character IDs, and
        // names of 1 and 100 code units. Names of 0 and 101 code units were refused.
        var orders = result.Steps[^1].Modern.State.Orders;
        Assert.Equal(6, orders.Length);
        Assert.Contains(orders, o => o.CustomerName.Length == 1);
        Assert.Contains(orders, o => o.CustomerName.Length == 100);
        Assert.Contains(orders, o => o.SubtotalCents == 1);
        Assert.Contains(orders, o => o is { SubtotalCents: 100_000_000, DiscountCents: 10_000_000 });
        Assert.Contains(orders, o => o.OrderId.Length == 48 && o.CustomerId.Length == 48 && o.PaymentReference.Length == 48);
    }

    [Fact]
    public async Task Zero_subtotal_is_caught_at_the_first_zero_subtotal_request_and_its_rows_persist()
    {
        var result = await Run("zero-subtotal", "rejects");
        var at = Array.FindIndex(result.Steps, s => s.Request.SubtotalCents == 0);
        var step = result.Steps[at];
        Assert.Equal("REQ-6", step.Request.RequestId);
        Assert.All(result.Steps[..at], s => Assert.Equal(StepClass.Passed, s.Check.Classification));

        Assert.Equal(RequestKind.Invalid, step.Check.Kind);
        Assert.Equal((400, 200), (step.Legacy.Status, step.Modern.Status));
        Assert.Equal(new[] { RuleId.HttpStatus, RuleId.OrderState, RuleId.UnexpectedCapture, RuleId.RejectedWrote },
            step.Check.ModernViolations.Select(v => v.Rule));
        Assert.All(step.Check.ModernViolations, v => Assert.Equal(Violation.New, v.Persistence));
        Assert.Contains(step.Modern.State.Captures, c => c is { PaymentId: "PAY-F", OrderId: "ORD-F", Cents: 0 });

        // The order and capture it should never have written stay, so they persist. The status
        // and the write were events of REQ-6 alone.
        var next = result.Steps[at + 1].Check.ModernViolations;
        Assert.Equal(new[] { RuleId.OrderState, RuleId.UnexpectedCapture }, next.Select(v => v.Rule));
        Assert.All(next, v => Assert.Equal(Violation.Persisting, v.Persistence));
        Assert.Equal("Blocked", result.Verdict);
    }
}
