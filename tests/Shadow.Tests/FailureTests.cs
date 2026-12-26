using System.Text.Json;
using Shadow.Core;
using Shadow.Runner;
using Shadow.Runner.Adapters;

namespace Shadow.Tests;

// Contract 2.0: a checkout whose payment write fails must get a 5xx and leave nothing behind.
public sealed class FailureTests
{
    private static readonly Checkout A = new("REQ-1", "ORD-A", "CUS-A", "PAY-A", "Standard", 12500, "Ada Okafor");
    private static readonly Checkout B = new("REQ-2", "ORD-B", "CUS-B", "PAY-B", "Standard", 8000, "Ben Smith");
    private static readonly Checkout FailingB = B with { Fault = Fault.PaymentWriteFails };

    private static readonly State LedgerA =
        new([new("ORD-A", "CUS-A", "PAY-A", "Standard", 12500, 0, "Ada Okafor")], [new("PAY-A", "ORD-A", 12500)]);
    private static readonly Order OrderB = new("ORD-B", "CUS-B", "PAY-B", "Standard", 8000, 0, "Ben Smith");

    private static Observation Seen(int status, State state, params ChangedKey[] changes)
    {
        var reply = Reply.Received(status, "");
        return new Observation(reply.Status, reply.Body, reply.Receipt, null, state, 0, 1, changes);
    }

    private static Observation PlacedA()
    {
        var body = JsonSerializer.Serialize(new
        {
            orderId = "ORD-A", paymentId = "PAY-A", customerId = "CUS-A", customerName = "Ada Okafor", subtotalCents = 12500,
            discountCents = 0, totalCents = 12500, receiptId = Guid.NewGuid(), processedAtUtc = DateTime.UtcNow
        });
        var reply = Reply.Received(200, body);
        return new Observation(200, body, reply.Receipt, null, LedgerA, 0, 1, [new("Tickets", "1", "I", 1, null, "ORD-A")]);
    }

    private static Rules AfterA()
    {
        var rules = new Rules();
        Assert.Equal(RequestKind.New, rules.Check(A, PlacedA(), PlacedA()).Kind);
        return rules;
    }

    private static ChangedKey Insert(string table, string owner) => new(table, Guid.NewGuid().ToString(), "I", 1, null, owner);

    // ---- The kind ----

    [Fact]
    public void A_new_order_whose_payment_write_fails_is_failed_and_accepts_nothing()
    {
        var rules = AfterA();
        Assert.Equal(RequestKind.Failed, rules.Check(FailingB, Seen(500, LedgerA), Seen(500, LedgerA)).Kind);
        // The same order sent again without the fault is a new order, not a retry.
        Assert.Equal(RequestKind.New, rules.Check(B with { RequestId = "REQ-3" }, Seen(500, LedgerA), Seen(500, LedgerA)).Kind);
    }

    [Fact]
    public void A_fault_changes_nothing_for_a_request_that_writes_no_payment()
    {
        var rules = AfterA();
        var anything = Seen(200, LedgerA);
        Assert.Equal(RequestKind.Retry, rules.Check(A with { RequestId = "REQ-2", Fault = Fault.PaymentWriteFails }, anything, anything).Kind);
        Assert.Equal(RequestKind.Conflict,
            rules.Check(A with { RequestId = "REQ-3", PaymentId = "PAY-K", Fault = Fault.PaymentWriteFails }, anything, anything).Kind);
        Assert.Equal(RequestKind.Invalid,
            rules.Check(FailingB with { RequestId = "REQ-4", SubtotalCents = 0 }, anything, anything).Kind);
    }

    // ---- The reply: any 5xx, body not judged ----

    [Fact]
    public void Any_5xx_with_nothing_written_passes_and_two_different_5xx_agree()
    {
        var check = AfterA().Check(FailingB, Seen(500, LedgerA), Seen(503, LedgerA));
        Assert.Equal((RequestKind.Failed, StepClass.Passed, (bool?)true), (check.Kind, check.Classification, check.ReceiptsMatch));
        Assert.Empty(check.LegacyViolations);
        Assert.Empty(check.ModernViolations);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(400)]
    [InlineData(409)]
    [InlineData(499)]
    [InlineData(600)]
    public void Anything_but_a_5xx_breaks_the_status_rule(int status)
    {
        var check = AfterA().Check(FailingB, Seen(500, LedgerA), Seen(status, LedgerA));
        var v = Assert.Single(check.ModernViolations);
        Assert.Equal((RuleId.HttpStatus, "ORD-B", "5xx", status.ToString()), (v.Rule, v.Key, v.Expected, v.Actual));
        Assert.Equal($"Expected an HTTP 5xx status for a checkout whose payment write failed, got {status}.", v.Message);
        Assert.False(check.ReceiptsMatch);
    }

    // ---- Nothing left behind ----

    [Fact]
    public void An_order_left_behind_breaks_partial_write_and_the_ledger()
    {
        var leftBehind = Seen(500, LedgerA with { Orders = [.. LedgerA.Orders, OrderB] }, Insert("Purchases", "ORD-B"));
        var check = AfterA().Check(FailingB, Seen(500, LedgerA), leftBehind);
        Assert.Equal(new[] { "Unexpected order ORD-B.", "Failed checkout left 1 changed row behind." }, check.ModernViolations.Messages());
        Assert.Equal(new[] { RuleId.OrderState, RuleId.PartialWrite }, check.ModernViolations.Select(v => v.Rule));
        Assert.Equal(("changedKeys", "0", "1"),
            check.ModernViolations.Where(v => v.Rule == RuleId.PartialWrite).Select(v => (v.Field, v.Expected, v.Actual)).Single());
        Assert.Equal(StepClass.MigrationRegression, check.Classification);
    }

    [Fact]
    public void Partial_write_is_an_event_so_each_occurrence_is_new()
    {
        Assert.Contains(RuleId.PartialWrite, RuleId.Events);
        var rules = AfterA();
        var wrote = Seen(500, LedgerA, new ChangedKey("Tickets", "1", "U", 2, "ORD-A", "ORD-A"));
        var first = Classifier.Track(rules.Check(FailingB, Seen(500, LedgerA), wrote), null);
        var again = Classifier.Track(rules.Check(FailingB with { RequestId = "REQ-3" }, Seen(500, LedgerA), wrote), first);
        Assert.Equal(Violation.New, Assert.Single(again.ModernViolations, v => v.Rule == RuleId.PartialWrite).Persistence);
    }

    [Fact]
    public void A_lost_reply_to_a_failed_checkout_with_a_clean_ledger_is_inconclusive_and_nothing_is_missing()
    {
        var lost = Seen(0, LedgerA) with { TransportError = "TaskCanceledException: The request timed out." };
        var check = AfterA().Check(FailingB, Seen(500, LedgerA), lost);
        Assert.Equal(StepClass.Inconclusive, check.Classification);
        Assert.Empty(check.ModernViolations);
        Assert.False(check.HasMissingRows());
    }

    // ---- Scenarios and the fault itself ----

    [Fact]
    public void A_scenario_names_only_known_faults()
    {
        var read = Scenarios.Read("""[{ "requestId":"REQ-1", "orderId":"ORD-A", "fault":"payment-write-fails" }]""");
        Assert.Equal(Fault.PaymentWriteFails, Assert.Single(read.Requests).Fault);
        Assert.Throws<InvalidDataException>(() => Scenarios.Read("""[{ "requestId":"REQ-1", "fault":"disk-full" }]"""));
    }

    [Fact]
    public async Task The_fault_is_never_sent_to_an_app()
    {
        var recording = new Recording();
        await using (var sandbox = new Sandbox("unused", () => Task.CompletedTask, recording))
        {
            sandbox.Http.BaseAddress = new Uri("http://127.0.0.1/");
            await sandbox.CheckoutAsync(FailingB);
        }
        var sent = Assert.Single(recording.Bodies);
        Assert.DoesNotContain("fault", sent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"paymentId\":\"PAY-B\"", sent);
    }

    [Fact]
    public void Each_side_fails_its_own_payment_table_for_this_payment_only()
    {
        Assert.Equal(new PaymentTable("Tickets", "Remittance"), new LegacyProjection().Payments);
        Assert.Equal(new PaymentTable("Captures", "PaymentId"), new ModernProjection().Payments);
        var sql = Faults.CreateTrigger(new ModernProjection().Payments, "PAY-'B");
        Assert.Contains("ON dbo.[Captures] AFTER INSERT", sql);
        Assert.Contains("WHERE [PaymentId] = N'PAY-''B'", sql); // a quote in the ID is doubled
        Assert.Contains("THROW", sql);
    }
}
