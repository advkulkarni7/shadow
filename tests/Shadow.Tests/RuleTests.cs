using System.Text.Json;
using Shadow.Core;

namespace Shadow.Tests;

public sealed class RuleTests
{
    private static readonly Checkout Input = new("REQ-1", "EXAMPLE", "CUST", "PAY", "Standard", 12500);
    private static Observation Good()
    {
        var reply = JsonSerializer.SerializeToElement(new
        {
            orderId = "EXAMPLE", paymentId = "PAY", customerId = "CUST", subtotalCents = 12500,
            discountCents = 0, totalCents = 12500, receiptId = Guid.NewGuid(), processedAtUtc = DateTime.UtcNow
        });
        var state = new State([new("EXAMPLE", "CUST", "PAY", "Standard", 12500, 0)], [new("PAY", "EXAMPLE", 12500)]);
        return new Observation(200, reply.GetRawText(), reply, null, state, 0, 1,
            [new("Tickets", "1", "I", 1, null, "EXAMPLE")]);
    }

    [Fact]
    public void Two_identically_wrong_ledgers_match_but_cannot_pass()
    {
        var ok = Good();
        var wrong = ok with { State = ok.State with { Captures = [] } };
        var result = new Rules().Check(Input, wrong, wrong);
        Assert.True(result.ReceiptsMatch && result.StateMatches);
        Assert.NotEmpty(result.LegacyViolations);
        Assert.NotEmpty(result.ModernViolations);
        Assert.Equal("Blocked", result.Verdict);
    }

    [Fact]
    public void A_legacy_only_error_is_attributed_to_the_legacy_side()
    {
        var ok = Good();
        var result = new Rules().Check(Input, ok with { State = State.Empty }, ok);
        Assert.NotEmpty(result.LegacyViolations);
        Assert.Empty(result.ModernViolations);
        Assert.False(result.StateMatches);
    }

    [Fact]
    public void Ignore_only_two_well_formed_metadata_values()
    {
        Assert.Equal("Passed", new Rules().Check(Input, Good(), Good()).Verdict);
        var ok = Good();
        var changed = JsonSerializer.SerializeToElement(new
        {
            orderId = "EXAMPLE", paymentId = "PAY", customerId = "CUST",
            subtotalCents = 12500, discountCents = 0, totalCents = 12500,
            receiptId = "invalid", processedAtUtc = DateTime.UtcNow
        });
        var check = new Rules().Check(Input, ok, ok with { Receipt = changed });
        Assert.True(check.ReceiptsMatch);
        Assert.Equal("Blocked", check.Verdict);
    }

    [Fact]
    public void A_balanced_same_order_split_is_still_a_violation()
    {
        var ok = Good();
        var split = ok.State with { Captures = [new("PAY","EXAMPLE",6250),new("PAY","EXAMPLE",6250)] };
        var check = new Rules().Check(Input, ok, ok with { State = split });
        Assert.Equal(ok.State.TotalCents, split.TotalCents);
        Assert.False(check.StateMatches);
        Assert.Equal("Blocked", check.Verdict);
    }
}
