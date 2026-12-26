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
        Assert.True(result.ReceiptsMatch == true && result.StateMatches);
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

    // The same database evidence, but the HTTP reply never arrived.
    private static Observation Lost(Observation seen)
    {
        var lost = Reply.Lost("TaskCanceledException: The request timed out.");
        return seen with { Status = lost.Status, Body = lost.Body, Receipt = lost.Receipt, TransportError = lost.TransportError };
    }

    [Fact]
    public void A_lost_reply_with_a_correct_ledger_is_inconclusive()
    {
        var ok = Good();
        var check = new Rules().Check(Input, ok, Lost(ok));
        Assert.Null(check.ReceiptsMatch);
        Assert.True(check.StateMatches);
        Assert.Empty(check.LegacyViolations);
        Assert.Empty(check.ModernViolations);
        Assert.Equal("Inconclusive", check.Verdict);
    }

    [Fact]
    public void A_lost_reply_cannot_hide_a_ledger_violation()
    {
        var ok = Good();
        var misposted = Lost(ok) with { State = ok.State with { Captures = [new("PAY", "OTHER", 12500)] } };
        var check = new Rules().Check(Input, ok, misposted);
        Assert.Null(check.ReceiptsMatch);
        Assert.Equal(new[] { "PAY: expected owner EXAMPLE, found OTHER." }, check.ModernViolations);
        Assert.Equal("Blocked", check.Verdict);
    }

    [Fact]
    public void A_lost_reply_with_its_rows_missing_proves_nothing()
    {
        var ok = Good();
        var check = new Rules().Check(Input, ok, Lost(ok) with { State = State.Empty, ChangedKeys = [] });
        Assert.Empty(check.ModernViolations);
        Assert.Equal(new[] { "EXAMPLE: order not recorded.", "PAY: capture not recorded." }, check.ModernMissingRows);
        Assert.False(check.StateMatches);
        Assert.True(check.HasMissingRows());
        Assert.Equal("Inconclusive", check.Verdict);
    }

    [Fact]
    public void Wrong_rows_still_block_when_the_requested_rows_are_missing()
    {
        var ok = Good();
        // The order never appeared, but its payment landed on another order.
        var lost = Lost(ok) with { State = new State([], [new("PAY", "OTHER", 12500)]) };
        var check = new Rules().Check(Input, ok, lost);
        Assert.Equal(new[] { "EXAMPLE: order not recorded." }, check.ModernMissingRows);
        Assert.Contains("PAY: expected owner EXAMPLE, found OTHER.", check.ModernViolations);
        Assert.Equal("Blocked", check.Verdict);
    }

    [Fact]
    public void Missing_rows_are_violations_when_the_reply_arrived()
    {
        var ok = Good();
        var check = new Rules().Check(Input, ok, ok with { State = State.Empty, ChangedKeys = [] });
        Assert.Empty(check.ModernMissingRows);
        Assert.Equal(new[] { "EXAMPLE: order missing.", "PAY: expected 1 capture, found 0." }, check.ModernViolations);
        Assert.Equal("Blocked", check.Verdict);
    }

    [Fact]
    public void A_retry_rows_were_written_earlier_so_missing_ones_are_violations_even_after_a_lost_reply()
    {
        var ok = Good();
        var rules = new Rules();
        Assert.Equal("Passed", rules.Check(Input, ok, ok).Verdict);
        var retry = Input with { RequestId = "REQ-2" };
        var check = rules.Check(retry, ok, Lost(ok) with { State = State.Empty, ChangedKeys = [] });
        Assert.Empty(check.ModernMissingRows);
        Assert.Equal(new[] { "EXAMPLE: order missing.", "PAY: expected 1 capture, found 0." }, check.ModernViolations);
        Assert.Equal("Blocked", check.Verdict);
    }

    [Theory]
    [InlineData("", "Response body is empty.")]
    [InlineData("{\"orderId\":", "Response body is not valid JSON.")]
    [InlineData("<html>Server error</html>", "Response body is not valid JSON.")]
    public void An_empty_or_malformed_body_is_a_violation(string body, string message)
    {
        var ok = Good();
        var bad = ok with { Body = body, Receipt = Reply.Received(200, body).Receipt };
        var check = new Rules().Check(Input, ok, bad);
        Assert.Equal(new[] { message }, check.ModernViolations);
        Assert.Empty(check.LegacyViolations);
        Assert.False(check.ReceiptsMatch);
        Assert.Equal("Blocked", check.Verdict);
    }
}
