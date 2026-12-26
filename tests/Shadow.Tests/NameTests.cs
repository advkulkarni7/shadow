using System.Text.Json;
using Shadow.Core;

namespace Shadow.Tests;

// Contract 2.0: customer names are 1 to 100 UTF-16 code units, stored and returned exactly as sent.
public sealed class NameTests
{
    private const string Precomposed = "Ren\u00e9e Dub\u00e9";           // é as one code unit
    private const string Decomposed = "Rene\u0301e Dube\u0301";          // e followed by a combining accent

    private static readonly Checkout A = new("REQ-1", "ORD-A", "CUS-A", "PAY-A", "Standard", 12500, "Ada Okafor");

    private static Observation Placed(Checkout x, string storedName, string? receiptName = null)
    {
        var body = JsonSerializer.Serialize(new
        {
            orderId = x.OrderId, paymentId = x.PaymentId, customerId = x.CustomerId, customerName = receiptName ?? x.CustomerName,
            subtotalCents = x.SubtotalCents, discountCents = 0, totalCents = x.SubtotalCents,
            receiptId = Guid.NewGuid(), processedAtUtc = DateTime.UtcNow
        });
        var reply = Reply.Received(200, body);
        var state = new State([new(x.OrderId!, x.CustomerId!, x.PaymentId!, x.Tier!, x.SubtotalCents!.Value, 0, storedName)],
            [new(x.PaymentId!, x.OrderId!, x.SubtotalCents.Value)]);
        return new Observation(200, body, reply.Receipt, null, state, 0, 1, [new("Tickets", "1", "I", 1, null, x.OrderId)]);
    }

    // ---- Validation: 1 to 100 UTF-16 code units, any characters ----

    public static TheoryData<string, bool> Names => new()
    {
        { "", false },
        { "Q", true },
        { new string('A', 100), true },
        { new string('A', 101), false },
        { string.Concat(Enumerable.Repeat("🌻", 50)), true },          // 50 emoji are 100 code units
        { string.Concat(Enumerable.Repeat("🌻", 50)) + "A", false },  // 101 code units, though 51 characters
        { "🌻", true },
        { " ", true },                                                // any characters, even only a space
        { "प्रिया शर्मा", true },
        { Decomposed, true },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void A_name_is_1_to_100_utf16_code_units_of_any_characters(string name, bool valid) =>
        Assert.Equal(valid, Validation.Problem(A with { CustomerName = name }) is null);

    [Fact]
    public void A_name_is_required() =>
        Assert.Equal("customerName is missing", Validation.Problem(A with { CustomerName = null }));

    // ---- Stored and returned exactly, compared ordinally ----

    [Theory]
    [InlineData("Ada Okafor", "Ada Okafor", false)]
    [InlineData("Ada Okafor", "ada okafor", true)]          // case matters
    [InlineData("  Siân Ó Briain  ", "Siân Ó Briain", true)] // no trimming
    [InlineData(Decomposed, Precomposed, true)]             // no Unicode normalization
    [InlineData("Łukasz Wiśniewski", "Lukasz Wisniewski", true)]
    public void A_stored_name_must_equal_the_sent_name_in_every_code_unit(string sent, string stored, bool differs)
    {
        var request = A with { CustomerName = sent };
        var check = new Rules().Check(request, Placed(request, sent), Placed(request, stored));
        Assert.Empty(check.LegacyViolations);
        if (!differs)
        {
            Assert.Empty(check.ModernViolations);
            return;
        }
        var v = Assert.Single(check.ModernViolations);
        Assert.Equal((RuleId.OrderState, "ORD-A", "customerName", sent, stored), (v.Rule, v.Key, v.Field, v.Expected, v.Actual));
        // The receipt was right: only the ledger shows the damage.
        Assert.True(check.ReceiptsMatch);
    }

    [Fact]
    public void The_receipt_must_return_the_name_exactly_as_sent()
    {
        var request = A with { CustomerName = Decomposed };
        var check = new Rules().Check(request, Placed(request, Decomposed), Placed(request, Decomposed, receiptName: Precomposed));
        var v = Assert.Single(check.ModernViolations);
        Assert.Equal((RuleId.ReceiptContract, "customerName", Decomposed, Precomposed), (v.Rule, v.Field, v.Expected, v.Actual));
    }

    [Fact]
    public void A_retry_needs_the_same_name_in_every_code_unit_or_it_is_a_conflict()
    {
        var rules = new Rules();
        var placed = Placed(A, "Ada Okafor");
        Assert.Equal(RequestKind.New, rules.Check(A, placed, placed).Kind);
        Assert.Equal(RequestKind.Retry, rules.Check(A with { RequestId = "REQ-2" }, placed, placed).Kind);
        Assert.Equal(RequestKind.Conflict, rules.Check(A with { RequestId = "REQ-3", CustomerName = "ada okafor" }, placed, placed).Kind);
        Assert.Equal(RequestKind.Conflict, rules.Check(A with { RequestId = "REQ-4", CustomerName = "Ada Okafor " }, placed, placed).Kind);
    }
}
