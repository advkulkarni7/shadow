using Shadow.Core;
using Shadow.Runner;

namespace Shadow.Tests;

// Contract 2.0, the cutover: clean and dirty history rows, the migration rules and step 0.
// The ledgers a correct migration produces are written out by hand here, never computed by the
// rules under test.
public sealed class MigrationTests
{
    private static readonly HistoryRow H1 = new("ORD-H1", "CUS-H1", "Grace Hopper", "PAY-H1", "Standard", 120.00m, 0m, 120.00m);
    private static readonly HistoryRow H3 = new("ORD-H3", "CUS-H3", "Katherine Johnson", "PAY-H3", "Gold", 100.05m, 10.005m, 90.045m);
    private static readonly HistoryRow D1 = new("ORD-D1", "CUS-D1", "Dana Scully", "PAY-D1", "Standard", 50.00m, 0m, 45.00m);
    private static readonly HistoryRow[] History = [H1, H3, D1];

    // Legacy as written: every row, to the fraction of a cent.
    private static readonly State Legacy = State.From(
        [new("ORD-D1", "CUS-D1", "PAY-D1", "Standard", 5000, 0, "Dana Scully"),
         new("ORD-H1", "CUS-H1", "PAY-H1", "Standard", 12000, 0, "Grace Hopper"),
         new("ORD-H3", "CUS-H3", "PAY-H3", "Gold", 10005, 1000.5m, "Katherine Johnson")],
        [new("PAY-D1", "ORD-D1", 4500), new("PAY-H1", "ORD-H1", 12000), new("PAY-H3", "ORD-H3", 9004.5m)]);

    // Modern after a correct migration: H3's discount rounded half up to 1001, its capture
    // 10005 - 1001, and D1 listed instead of copied.
    private static readonly Order ModernH1 = new("ORD-H1", "CUS-H1", "PAY-H1", "Standard", 12000, 0, "Grace Hopper");
    private static readonly Order ModernH3 = new("ORD-H3", "CUS-H3", "PAY-H3", "Gold", 10005, 1001, "Katherine Johnson");
    private static readonly MigrationException ListedD1 = new("ORD-D1", "payment does not equal subtotal minus discount");
    private static readonly State Modern = State.From([ModernH1, ModernH3],
        [new("PAY-H1", "ORD-H1", 12000), new("PAY-H3", "ORD-H3", 9004)], [ListedD1]);

    private static Observation Seen(State state, params ChangedKey[] changes) =>
        new(0, "", Reply.Received(0, "").Receipt, null, state, 0, 1, changes);

    private static ChangedKey Insert(string table, string owner) => new(table, Guid.NewGuid().ToString(), "I", 1, null, owner);

    private static Assessment Migrate(State modern, params ChangedKey[] changes) =>
        new Rules(History).CheckMigration(Seen(Legacy), Seen(modern, changes));

    // ---- Units ----

    [Theory]
    [InlineData("100.0500", "10005")]
    [InlineData("10.0050", "1000.5")]
    [InlineData("1.2340", "123.4")]
    [InlineData("0.0001", "0.01")]
    [InlineData("-15.0000", "-1500")]
    public void Dollars_become_cents_exactly_and_never_rounded(string dollars, string cents) =>
        Assert.Equal(cents, Cents.FromDollars(decimal.Parse(dollars, System.Globalization.CultureInfo.InvariantCulture))
            .ToString(System.Globalization.CultureInfo.InvariantCulture));

    // ---- Clean and dirty rows ----

    public static TheoryData<HistoryRow, string?> Rows => new()
    {
        { H1, null },
        { H3, null },                                                     // a sub-cent discount is clean
        { H1 with { Subtotal = 0.01m, Paid = 0.01m }, null },
        { H1 with { Subtotal = 1_000_000.00m, Paid = 1_000_000.00m }, null },
        { H1 with { Discount = 120.00m, Paid = 0m }, null },              // a discount of the whole subtotal
        { H1 with { CustomerName = new string('A', 100) }, null },
        { H1 with { OrderId = "ord-h1" }, "order ID is not in the current format" },
        { H1 with { PaymentId = "PAY H1" }, "payment ID is not in the current format" },
        { H1 with { CustomerId = "" }, "customer ID is missing or not in the current format" },
        { H1 with { CustomerName = "" }, "customer name is not 1 to 100 UTF-16 code units" },
        { H1 with { CustomerName = new string('A', 101) }, "customer name is not 1 to 100 UTF-16 code units" },
        { H1 with { Subtotal = 0m, Paid = 0m }, "subtotal is not a whole number of cents from $0.01 to $1,000,000.00" },
        { H1 with { Subtotal = -15m, Paid = -15m }, "subtotal is not a whole number of cents from $0.01 to $1,000,000.00" },
        { H1 with { Subtotal = 1_000_000.01m, Paid = 1_000_000.01m }, "subtotal is not a whole number of cents from $0.01 to $1,000,000.00" },
        { H1 with { Subtotal = 120.005m, Paid = 120.005m }, "subtotal is not a whole number of cents from $0.01 to $1,000,000.00" },
        { H1 with { Discount = -1m, Paid = 121m }, "discount is negative or more than the subtotal" },
        { H1 with { Discount = 120.01m, Paid = -0.01m }, "discount is negative or more than the subtotal" },
        { D1, "payment does not equal subtotal minus discount" },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void A_history_row_is_clean_or_has_the_first_reason_it_is_dirty(HistoryRow row, string? reason) =>
        Assert.Equal(reason, Migration.Problem(row));

    [Theory]
    [InlineData("10.005", 1001)]  // half a cent rounds up
    [InlineData("1.234", 123)]
    [InlineData("1.235", 124)]
    [InlineData("1.2349", 123)]
    [InlineData("10.00", 1000)]
    public void A_discount_is_rounded_half_up_and_the_capture_is_the_subtotal_minus_it(string discount, long cents)
    {
        var amount = decimal.Parse(discount, System.Globalization.CultureInfo.InvariantCulture);
        var (order, capture) = Migration.AsModern(H3 with { Discount = amount, Paid = H3.Subtotal - amount });
        Assert.Equal(cents, order.DiscountCents);
        Assert.Equal(10005 - cents, capture.Cents);
    }

    // ---- Step 0 ----

    [Fact]
    public void A_correct_migration_passes_with_legacy_rows_exact_and_modern_rows_converted()
    {
        var check = Migrate(Modern, Insert("Purchases", "ORD-H1"), Insert("Captures", "ORD-H1"), Insert("Purchases", "ORD-H3"),
            Insert("Captures", "ORD-H3"), Insert("MigrationExceptions", "ORD-D1"));
        Assert.Equal((RequestKind.Migration, StepClass.Passed, true, (bool?)null),
            (check.Kind, check.Classification, check.StateMatches, check.ReceiptsMatch));
        Assert.Empty(check.LegacyViolations);
        Assert.Empty(check.ModernViolations);
        // Legacy is expected to hold the history as written, modern the migrated rows.
        Assert.Equal(new[]
        {
            new Allocation("ORD-D1", 4500, 4500, 0, 0),
            new Allocation("ORD-H1", 12000, 12000, 12000, 12000),
            new Allocation("ORD-H3", 9004.5m, 9004.5m, 9004, 9004),
        }, check.ByOrder);
        // The totals keep each side's expectation apart, summed exactly.
        Assert.Equal(new CentsTotals(25504.5m, 25504.5m, 21004, 21004), CentsTotals.Of(check.ByOrder));
    }

    [Fact]
    public void A_truncated_discount_breaks_the_order_and_the_capture()
    {
        var truncated = State.From([ModernH1, ModernH3 with { DiscountCents = 1000 }],
            [new("PAY-H1", "ORD-H1", 12000), new("PAY-H3", "ORD-H3", 9005)], [ListedD1]);
        Assert.Equal(new[] { "ORD-H3: expected discountCents 1001, found 1000.", "PAY-H3: expected 9004 cents, found 9005." },
            Migrate(truncated).ModernViolations.Messages());
    }

    [Fact]
    public void A_dirty_row_must_be_listed_and_a_listed_row_must_be_dirty_and_listed_once()
    {
        var dropped = Migrate(Modern with { Exceptions = [] }).ModernViolations;
        var missing = Assert.Single(dropped);
        Assert.Equal((RuleId.ExceptionMissing, "ORD-D1", "listed", "true", "false"),
            (missing.Rule, missing.Key, missing.Field, missing.Expected, missing.Actual));
        Assert.Equal("ORD-D1: a dirty history row is not listed as a migration exception (payment does not equal subtotal minus discount).",
            missing.Message);

        var extra = Migrate(Modern with { Exceptions = [ListedD1, ListedD1, new("ORD-H1", "why not"), new("ORD-X9", "?")] });
        Assert.Equal(new[]
        {
            "ORD-D1: listed 2 times as a migration exception.",
            "ORD-H1: listed as a migration exception, but the row is clean.",
            "ORD-X9: listed as a migration exception, but legacy has no such row.",
        }, extra.ModernViolations.Messages());
        Assert.All(extra.ModernViolations, v => Assert.Equal(RuleId.ExceptionUnexpected, v.Rule));
    }

    [Fact]
    public void The_reason_text_is_not_judged() =>
        Assert.Empty(Migrate(Modern with { Exceptions = [new("ORD-D1", "anything at all")] }).ModernViolations);

    [Fact]
    public void Every_row_is_migrated_or_listed_never_both_and_never_neither()
    {
        // Neither: a clean row left out.
        var leftOut = Migrate(State.From([ModernH3], [new("PAY-H3", "ORD-H3", 9004)], [ListedD1]));
        Assert.Equal(new[] { "ORD-H1: order missing.", "PAY-H1: expected 1 capture, found 0." }, leftOut.ModernViolations.Messages());

        // Both: a dirty row copied as well as listed.
        var copied = Migrate(State.From([ModernH1, ModernH3, new("ORD-D1", "CUS-D1", "PAY-D1", "Standard", 5000, 0, "Dana Scully")],
            [new("PAY-H1", "ORD-H1", 12000), new("PAY-H3", "ORD-H3", 9004), new("PAY-D1", "ORD-D1", 4500)], [ListedD1]));
        Assert.Equal(new[] { "Unexpected order ORD-D1.", "Unexpected capture PAY-D1 on ORD-D1." }, copied.ModernViolations.Messages());
    }

    [Fact]
    public void A_migrated_name_must_be_copied_character_for_character()
    {
        var garbled = Migrate(Modern with { Orders = [ModernH1 with { CustomerName = "Grace Hopper " }, ModernH3] });
        var v = Assert.Single(garbled.ModernViolations);
        Assert.Equal((RuleId.OrderState, "customerName", "Grace Hopper", "Grace Hopper "), (v.Rule, v.Field, v.Expected, v.Actual));
    }

    [Fact]
    public void The_migration_may_only_insert_into_modern_and_must_not_touch_legacy()
    {
        var rules = new Rules(History);
        var check = rules.CheckMigration(
            Seen(Legacy, new ChangedKey("Tickets", "1", "U", 2, "ORD-H1", "ORD-H1")),
            Seen(Modern, Insert("Purchases", "ORD-H1"), new ChangedKey("Captures", "9", "D", 2, "ORD-H9", null)));
        Assert.Equal(("Tickets", "no change"), check.LegacyViolations.Select(v => (v.Field, v.Expected)).Single());
        Assert.Equal(("Captures", "inserts only"), check.ModernViolations.Select(v => (v.Field, v.Expected)).Single());
        Assert.All(check.LegacyViolations.Concat(check.ModernViolations), v => Assert.Equal(RuleId.UnexpectedChange, v.Rule));
    }

    // ---- After the cutover ----

    [Fact]
    public void After_the_cutover_each_side_keeps_its_own_history_and_a_missing_exception_persists()
    {
        var rules = new Rules(History);
        var zero = Classifier.Track(rules.CheckMigration(Seen(Legacy), Seen(Modern with { Exceptions = [] })), null);

        // A new order, held the same way on both sides. Legacy still holds its rows exactly, modern
        // its converted rows.
        var request = new Checkout("REQ-1", "ORD-N1", "CUS-N1", "PAY-N1", "Standard", 5000, "Ada Okafor");
        var order = new Order("ORD-N1", "CUS-N1", "PAY-N1", "Standard", 5000, 0, "Ada Okafor");
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            orderId = "ORD-N1", paymentId = "PAY-N1", customerId = "CUS-N1", customerName = "Ada Okafor",
            subtotalCents = 5000, discountCents = 0, totalCents = 5000, receiptId = Guid.NewGuid(), processedAtUtc = DateTime.UtcNow
        });
        Observation Placed(State before, string table) => new(200, body, Reply.Received(200, body).Receipt, null,
            State.From([.. before.Orders, order], [.. before.Captures, new("PAY-N1", "ORD-N1", 5000)], before.Exceptions),
            1, 2, [Insert(table, "ORD-N1")]);
        var next = Classifier.Track(rules.Check(request, Placed(Legacy, "Tickets"), Placed(Modern with { Exceptions = [] }, "Purchases")), zero);

        Assert.Empty(next.LegacyViolations);
        var persisting = Assert.Single(next.ModernViolations);
        Assert.Equal((RuleId.ExceptionMissing, Violation.Persisting), (persisting.Rule, persisting.Persistence));
        Assert.False(next.StateMatches);   // modern lacks the exception that legacy's dirty row calls for
    }

    [Fact]
    public void A_request_may_reuse_a_clean_whole_cent_history_order_but_a_different_payload_conflicts()
    {
        var rules = new Rules(History);
        var anything = Seen(Legacy);
        var retry = new Checkout("REQ-1", "ORD-H1", "CUS-H1", "PAY-H1", "Standard", 12000, "Grace Hopper");
        Assert.Equal(RequestKind.Retry, rules.Check(retry, anything, anything).Kind);
        Assert.Equal(RequestKind.Conflict, rules.Check(retry with { RequestId = "REQ-2", SubtotalCents = 12001 }, anything, anything).Kind);
    }

    [Fact]
    public void A_retry_of_a_pre_cutover_order_expects_its_stored_values_converted_never_re_priced()
    {
        // An older pricing rule gave this Gold order 5%; today's rule would give 10%.
        var older = new HistoryRow("ORD-H2", "CUS-H2", "Alan Turing", "PAY-H2", "Gold", 100.00m, 5.00m, 95.00m);
        var rules = new Rules([older]);
        var history = State.From([new("ORD-H2", "CUS-H2", "PAY-H2", "Gold", 10000, 500, "Alan Turing")], [new("PAY-H2", "ORD-H2", 9500)]);
        Observation Replied(int discount, int total)
        {
            var body = System.Text.Json.JsonSerializer.Serialize(new
            {
                orderId = "ORD-H2", paymentId = "PAY-H2", customerId = "CUS-H2", customerName = "Alan Turing",
                subtotalCents = 10000, discountCents = discount, totalCents = total, receiptId = Guid.NewGuid(), processedAtUtc = DateTime.UtcNow
            });
            return new Observation(200, body, Reply.Received(200, body).Receipt, null, history, 1, 1, []);
        }
        var retry = new Checkout("REQ-1", "ORD-H2", "CUS-H2", "PAY-H2", "Gold", 10000, "Alan Turing");
        var stored = rules.Check(retry, Replied(500, 9500), Replied(500, 9500));
        Assert.Equal((RequestKind.Retry, StepClass.Passed), (stored.Kind, stored.Classification));

        var repriced = rules.Check(retry with { RequestId = "REQ-2" }, Replied(500, 9500), Replied(1000, 9000));
        Assert.Equal(RequestKind.Retry, repriced.Kind);
        Assert.Equal(new (string, string?, string?)[] { ("discountCents", "500", "1000"), ("totalCents", "9500", "9000") },
            repriced.ModernViolations.Select(v => (v.Field, v.Expected, v.Actual)));
    }

    // ---- The scenario file ----

    private const string Row = """{ "orderId":"ORD-H1", "customerId":"CUS-H1", "customerName":"G", "paymentId":"PAY-H1", "tier":"Standard", "subtotal":1.00, "discount":0, "paid":1.00 }""";

    [Fact]
    public void A_scenario_can_list_a_history_before_its_requests()
    {
        var scenario = Scenarios.Read($$"""{ "history": [{{Row}}], "requests": [{ "requestId":"REQ-1" }] }""");
        Assert.Equal(new HistoryRow("ORD-H1", "CUS-H1", "G", "PAY-H1", "Standard", 1.00m, 0m, 1.00m), Assert.Single(scenario.History));
        Assert.Equal("REQ-1", Assert.Single(scenario.Requests).RequestId);
        Assert.Empty(Scenarios.Read("""[{ "requestId":"REQ-1" }]""").History);
    }

    [Theory]
    [InlineData("""{ "orderId":"ORD-H1", "customerId":"C", "customerName":"G", "paymentId":"P", "tier":"Standard", "subtotal":1.00001, "discount":0, "paid":1.00001 }""")]
    [InlineData("""{ "orderId":"ORD-H1", "customerId":"C", "customerName":"G", "paymentId":"P", "tier":"Platinum", "subtotal":1, "discount":0, "paid":1 }""")]
    public void A_history_row_must_fit_legacy_s_table(string row) =>
        Assert.Throws<InvalidDataException>(() => Scenarios.Read($$"""{ "history": [{{row}}], "requests": [] }"""));

    [Theory]
    [InlineData("MIGRATION", "ORD-N1")]   // the name of step 0
    [InlineData("REQ-1", "ORD-D1")]       // the ID of a dirty row
    [InlineData("REQ-1", "ORD-H3")]       // the ID of a row with a sub-cent discount
    public void Requests_may_not_take_step_0_s_name_or_reuse_a_dirty_or_sub_cent_row(string requestId, string orderId)
    {
        var rows = string.Join(", ", new[] { Row,
            """{ "orderId":"ORD-D1", "customerId":"CUS-D1", "customerName":"D", "paymentId":"PAY-D1", "tier":"Standard", "subtotal":50, "discount":0, "paid":45 }""",
            """{ "orderId":"ORD-H3", "customerId":"CUS-H3", "customerName":"K", "paymentId":"PAY-H3", "tier":"Gold", "subtotal":100.05, "discount":10.005, "paid":90.045 }""" });
        Assert.Throws<InvalidDataException>(() => Scenarios.Read(
            $$"""{ "history": [{{rows}}], "requests": [{ "requestId":"{{requestId}}", "orderId":"{{orderId}}" }] }"""));
    }
}
