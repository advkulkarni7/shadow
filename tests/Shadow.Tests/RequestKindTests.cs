using System.Text.Json;
using Shadow.Core;
using Shadow.Runner;

namespace Shadow.Tests;

// Contract 2.0: validation, the four request kinds, and how rejected requests are judged.
public sealed class RequestKindTests
{
    private static readonly Checkout A = new("REQ-1", "ORD-A", "CUS-A", "PAY-A", "Standard", 12500, "Ada Okafor");
    private static readonly State LedgerA =
        new([new("ORD-A", "CUS-A", "PAY-A", "Standard", 12500, 0, "Ada Okafor")], [new("PAY-A", "ORD-A", 12500)]);
    private static readonly string ReceiptA = JsonSerializer.Serialize(new
    {
        orderId = "ORD-A", paymentId = "PAY-A", customerId = "CUS-A", customerName = "Ada Okafor", subtotalCents = 12500,
        discountCents = 0, totalCents = 12500, receiptId = Guid.NewGuid(), processedAtUtc = DateTime.UtcNow
    });

    private static Observation Seen(int status, string body, State state, params ChangedKey[] changes)
    {
        var reply = Reply.Received(status, body);
        return new Observation(reply.Status, reply.Body, reply.Receipt, null, state, 0, 1, changes);
    }

    private static ChangedKey Insert(string table, string owner) => new(table, Guid.NewGuid().ToString(), "I", 1, null, owner);

    // Rules that have accepted order A, as legacy and modern both reported it.
    private static Rules AfterA()
    {
        var rules = new Rules();
        var placed = Seen(200, ReceiptA, LedgerA, Insert("Tickets", "ORD-A"));
        Assert.Equal(RequestKind.New, rules.Check(A, placed, placed).Kind);
        return rules;
    }

    // ---- Validation, on both sides of every limit ----

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(100_000_000, true)]
    [InlineData(100_000_001, false)]
    public void Subtotal_must_be_from_1_to_100_000_000(long subtotal, bool valid) =>
        Assert.Equal(valid, Validation.Problem(A with { SubtotalCents = subtotal }) is null);

    public static TheoryData<string, bool> Ids => new()
    {
        { "", false },                          // 0 characters
        { "A", true },                          // 1 character
        { new string('X', 48), true },
        { new string('X', 49), false },
        { "AZ09-", true },                      // the ends of each allowed range, and the hyphen
        { "ORD-a", false },                     // a lowercase letter
        { "ORD@", false }, { "ORD[", false },   // just before A and just after Z
        { "ORD/", false }, { "ORD:", false },   // just before 0 and just after 9
        { "ORD_A", false }, { "ORD A", false }, { "ORD-É", false }, { "ORD-Ａ", false },
    };

    [Theory]
    [MemberData(nameof(Ids))]
    public void Every_id_field_is_1_to_48_uppercase_letters_digits_or_hyphens(string id, bool valid)
    {
        Assert.Equal(valid, Validation.Problem(A with { RequestId = id }) is null);
        Assert.Equal(valid, Validation.Problem(A with { OrderId = id }) is null);
        Assert.Equal(valid, Validation.Problem(A with { PaymentId = id }) is null);
        Assert.Equal(valid, Validation.Problem(A with { CustomerId = id }) is null);
    }

    [Theory]
    [InlineData("Standard", true)]
    [InlineData("Gold", true)]
    [InlineData("gold", false)]
    [InlineData("GOLD", false)]
    [InlineData("Platinum", false)]
    [InlineData("", false)]
    [InlineData("Gold ", false)]
    public void Tier_is_exactly_Standard_or_Gold(string tier, bool valid) =>
        Assert.Equal(valid, Validation.Problem(A with { Tier = tier }) is null);

    [Fact]
    public void Every_field_is_required()
    {
        Assert.Equal("orderId is missing", Validation.Problem(A with { OrderId = null }));
        Assert.Equal("paymentId is missing", Validation.Problem(A with { PaymentId = null }));
        Assert.Equal("customerId is missing", Validation.Problem(A with { CustomerId = null }));
        Assert.Equal("tier is missing", Validation.Problem(A with { Tier = null }));
        Assert.Equal("subtotalCents is missing", Validation.Problem(A with { SubtotalCents = null }));
        Assert.Equal("requestId is missing", Validation.Problem(A with { RequestId = null! }));
        Assert.Null(Validation.Problem(A));
    }

    // ---- The four kinds ----

    private static readonly Observation Anything = Seen(200, "", State.Empty);

    [Fact]
    public void A_new_order_then_an_exact_retry_with_another_request_id()
    {
        var rules = AfterA();
        Assert.Equal(RequestKind.Retry, rules.Check(A with { RequestId = "REQ-2" }, Anything, Anything).Kind);
        Assert.Equal(RequestKind.New, rules.Check(new("REQ-3", "ORD-B", "CUS-A", "PAY-B", "Gold", 12500, "Ada Okafor"), Anything, Anything).Kind);
    }

    public static TheoryData<Checkout> ConflictsWithA => new()
    {
        A with { RequestId = "REQ-2", PaymentId = "PAY-K" },      // the order ID with another payment
        A with { RequestId = "REQ-2", CustomerId = "CUS-K" },
        A with { RequestId = "REQ-2", Tier = "Gold" },
        A with { RequestId = "REQ-2", SubtotalCents = 12501 },
        A with { RequestId = "REQ-2", OrderId = "ORD-K" },         // the payment ID on another order
    };

    [Theory]
    [MemberData(nameof(ConflictsWithA))]
    public void Reusing_an_order_or_payment_id_with_any_other_payload_is_a_conflict(Checkout request) =>
        Assert.Equal(RequestKind.Conflict, AfterA().Check(request, Anything, Anything).Kind);

    [Fact]
    public void Validation_comes_first_and_a_rejected_request_never_accepts_its_ids()
    {
        var rules = AfterA();
        // Invalid, even though it reuses order A's IDs.
        Assert.Equal(RequestKind.Invalid, rules.Check(A with { RequestId = "REQ-2", SubtotalCents = 0 }, Anything, Anything).Kind);
        // A conflict and an invalid request mention ORD-K and PAY-K, but neither accepts them.
        Assert.Equal(RequestKind.Conflict, rules.Check(A with { RequestId = "REQ-3", PaymentId = "PAY-K" }, Anything, Anything).Kind);
        Assert.Equal(RequestKind.Invalid, rules.Check(new("REQ-4", "ORD-K", "CUS-K", "PAY-K", "Platinum", 1, "Kofi Mensah"), Anything, Anything).Kind);
        Assert.Equal(RequestKind.New, rules.Check(new("REQ-5", "ORD-K", "CUS-K", "PAY-K", "Standard", 1, "Kofi Mensah"), Anything, Anything).Kind);
        // Order A is unchanged, so its exact retry is still a retry.
        Assert.Equal(RequestKind.Retry, rules.Check(A with { RequestId = "REQ-6" }, Anything, Anything).Kind);
    }

    // ---- Judging rejected requests ----

    [Fact]
    public void A_rejection_is_judged_on_its_status_and_on_writing_nothing_never_on_its_body()
    {
        var rules = AfterA();
        var invalid = rules.Check(A with { RequestId = "REQ-2", OrderId = "ord-b" },
            Seen(400, "", LedgerA), Seen(400, """{"title":"Bad request"}""", LedgerA));
        Assert.Equal((RequestKind.Invalid, "Passed", true), (invalid.Kind, invalid.Verdict, invalid.ReceiptsMatch));
        Assert.Empty(invalid.LegacyViolations);
        Assert.Empty(invalid.ModernViolations);

        var conflict = rules.Check(A with { RequestId = "REQ-3", PaymentId = "PAY-K" }, Seen(409, "", LedgerA), Seen(409, "", LedgerA));
        Assert.Equal((RequestKind.Conflict, "Passed"), (conflict.Kind, conflict.Verdict));
    }

    [Fact]
    public void An_invalid_request_that_is_accepted_breaks_the_status_and_rejected_wrote_rules()
    {
        var rules = AfterA();
        var zero = new Checkout("REQ-2", "ORD-F", "CUS-F", "PAY-F", "Standard", 0, "Farid Haddad");
        var accepted = Seen(200, ReceiptA,
            new([.. LedgerA.Orders, new("ORD-F", "CUS-F", "PAY-F", "Standard", 0, 0, "Farid Haddad")], [.. LedgerA.Captures, new("PAY-F", "ORD-F", 0)]),
            Insert("Purchases", "ORD-F"), Insert("Captures", "ORD-F"));
        var check = rules.Check(zero, Seen(400, "", LedgerA), accepted);

        Assert.Equal(RequestKind.Invalid, check.Kind);
        Assert.Empty(check.LegacyViolations);
        Assert.Equal(new[]
        {
            "Expected HTTP 400 for an invalid request (subtotalCents is not from 1 to 100,000,000), got 200.",
            "Unexpected order ORD-F.",
            "Unexpected capture PAY-F on ORD-F.",
            "Invalid request wrote to the ledger.",
        }, check.ModernViolations.Messages());
        Assert.Equal(new[] { RuleId.HttpStatus, RuleId.OrderState, RuleId.UnexpectedCapture, RuleId.RejectedWrote },
            check.ModernViolations.Select(v => v.Rule));
        Assert.Equal(("ORD-F", "changedKeys", "0", "2"),
            check.ModernViolations.Where(v => v.Rule == RuleId.RejectedWrote).Select(v => (v.Key, v.Field, v.Expected, v.Actual)).Single());
        Assert.Equal(StepClass.MigrationRegression, check.Classification);
    }

    [Fact]
    public void A_conflict_must_get_409_and_write_nothing()
    {
        var rules = AfterA();
        var reuse = A with { RequestId = "REQ-2", PaymentId = "PAY-K" };
        var check = rules.Check(reuse, Seen(409, "", LedgerA), Seen(400, "", LedgerA, Insert("Captures", "ORD-A")));
        Assert.Equal(new[]
        {
            "Expected HTTP 409 for a conflict with an earlier order, got 400.",
            "Conflicting request wrote to the ledger.",
        }, check.ModernViolations.Messages());
        Assert.False(check.ReceiptsMatch);
    }

    [Fact]
    public void A_request_without_an_order_id_is_named_by_its_request_id()
    {
        var rules = AfterA();
        var check = rules.Check(A with { RequestId = "REQ-2", OrderId = null }, Seen(400, "", LedgerA), Seen(200, ReceiptA, LedgerA));
        var status = Assert.Single(check.ModernViolations);
        Assert.Equal(("REQ-2", RuleId.HttpStatus, "Expected HTTP 400 for an invalid request (orderId is missing), got 200."),
            (status.Key, status.Rule, status.Message));
        Assert.Empty(status.Orders);
    }

    [Fact]
    public void A_lost_reply_to_a_rejected_request_with_a_clean_ledger_is_inconclusive_and_nothing_is_missing()
    {
        var rules = AfterA();
        var lost = Seen(0, "", LedgerA) with { TransportError = "TaskCanceledException: The request timed out." };
        var check = rules.Check(A with { RequestId = "REQ-2", SubtotalCents = 0 }, Seen(400, "", LedgerA), lost);
        Assert.Equal((StepClass.Inconclusive, (bool?)null), (check.Classification, check.ReceiptsMatch));
        Assert.Empty(check.ModernViolations);
        Assert.False(check.HasMissingRows());

        // Rows it should never have written still prove a violation.
        var wrote = lost with { State = new([.. LedgerA.Orders, new("ORD-A2", "CUS-A", "PAY-A2", "Standard", 1, 0, "Ada Okafor")], LedgerA.Captures),
            ChangedKeys = [Insert("Purchases", "ORD-A2")] };
        var proven = rules.Check(new("REQ-3", "ORD-A2", "CUS-A", "PAY-A2", "Standard", 0, "Ada Okafor"), Seen(400, "", LedgerA), wrote);
        Assert.Equal(new[] { RuleId.OrderState, RuleId.RejectedWrote }, proven.ModernViolations.Select(v => v.Rule));
        Assert.Equal("Blocked", proven.Verdict);
    }

    [Fact]
    public void A_lost_reply_to_a_conflict_cannot_excuse_the_earlier_order_going_missing()
    {
        // The conflict reuses ORD-A. Only a new order's own rows can be missing without proof,
        // so order A, written by REQ-1, missing after the conflict is a violation.
        var rules = AfterA();
        var lost = Seen(0, "", State.Empty, new ChangedKey("Tickets", "1", "D", 2, "ORD-A", null))
            with { TransportError = "HttpRequestException: Connection reset." };
        var check = rules.Check(A with { RequestId = "REQ-2", PaymentId = "PAY-K" }, Seen(409, "", LedgerA), lost);
        Assert.False(check.HasMissingRows());
        Assert.Equal(new[] { "ORD-A: order missing.", "PAY-A: expected 1 capture, found 0." },
            check.ModernViolations.Where(v => v.Rule is RuleId.OrderState or RuleId.CaptureCount).Messages());
        Assert.Equal("Blocked", check.Verdict);
    }

    [Fact]
    public void Rejected_wrote_is_an_event_so_each_occurrence_is_new()
    {
        Assert.Contains(RuleId.RejectedWrote, RuleId.Events);
        var rules = AfterA();
        var wrote = Seen(400, "", LedgerA, new ChangedKey("Purchases", "1", "U", 2, "ORD-A", "ORD-A"));
        var first = Classifier.Track(rules.Check(A with { RequestId = "REQ-2", Tier = "Silver" }, Seen(400, "", LedgerA), wrote), null);
        var again = Classifier.Track(rules.Check(A with { RequestId = "REQ-3", Tier = "Silver" }, Seen(400, "", LedgerA), wrote), first);
        Assert.Equal(Violation.New, Assert.Single(again.ModernViolations, v => v.Rule == RuleId.RejectedWrote).Persistence);
    }

    // ---- Scenarios and sending ----

    [Fact]
    public void A_scenario_keeps_a_left_out_field_missing_and_needs_a_request_id_per_request()
    {
        var read = Scenarios.Read("""[{ "requestId":"REQ-1", "orderId":"ORD-A", "paymentId":"PAY-A", "tier":"Gold", "subtotalCents":5 }]""");
        Assert.Equal(new Checkout("REQ-1", "ORD-A", null, "PAY-A", "Gold", 5, null), Assert.Single(read.Requests));
        Assert.Throws<InvalidDataException>(() => Scenarios.Read("""[{ "orderId":"ORD-A" }]"""));
        Assert.Throws<InvalidDataException>(() => Scenarios.Read("""[{ "requestId":"" }]"""));
        Assert.Throws<InvalidDataException>(() => Scenarios.Read("""[{ "requestId":"REQ-1" }, { "requestId":"REQ-1" }]"""));
        Assert.Throws<InvalidDataException>(() => Scenarios.Read("[]"));
    }

    [Fact]
    public void A_missing_field_is_left_out_of_the_request_that_is_sent()
    {
        var sent = JsonSerializer.Serialize(new Checkout("REQ-1", "ORD-A", null, "PAY-A", "Gold", 5, null), Sandbox.RequestJson);
        Assert.Equal("""{"requestId":"REQ-1","orderId":"ORD-A","paymentId":"PAY-A","tier":"Gold","subtotalCents":5}""", sent);
    }
}
