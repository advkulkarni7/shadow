using System.Text.Json;
using Shadow.Core;
using Shadow.Runner;

namespace Shadow.Tests;

// Faults injected between Shadow and the modern app on REQ-2. Run() also checks that no
// run stops early and that every request keeps its step. When the reply can't be trusted,
// the database evidence decides.
public sealed partial class SqlTests
{
    [Fact]
    public async Task An_empty_200_cannot_hide_a_misposted_payment()
    {
        var result = await Run("mispost", modernFault: new Inject("REQ-2", ReplyFault.EmptyOk));
        var step = result.Steps[1];
        Assert.Equal((200, ""), (step.Modern.Status, step.Modern.Body));
        Assert.Equal(JsonValueKind.Object, step.Legacy.Receipt.ValueKind);
        Assert.Contains("Response body is empty.", step.Check.ModernViolations.Messages());
        Assert.Contains("PAY-B: expected owner ORD-B, found ORD-A.", step.Check.ModernViolations.Messages());
        Assert.Contains(step.Modern.ChangedKeys, x => x.Table == "Captures" && x.CurrentOwner == "ORD-A");
        Assert.Equal("Blocked", step.Check.Verdict);
        Assert.Equal("Blocked", result.Verdict);
    }

    [Fact]
    public async Task A_valid_new_order_answered_409_without_writing_is_blocked()
    {
        var result = await Run("clean", modernFault: new Inject("REQ-2", ReplyFault.ConflictWithoutForwarding));
        var step = result.Steps[1];
        Assert.Equal((409, ""), (step.Modern.Status, step.Modern.Body));
        Assert.Empty(step.Modern.ChangedKeys);
        Assert.DoesNotContain(step.Modern.State.Orders, x => x.OrderId == "ORD-B");
        Assert.Contains("Expected HTTP 200, got 409.", step.Check.ModernViolations.Messages());
        Assert.Contains("PAY-B: expected 1 capture, found 0.", step.Check.ModernViolations.Messages());
        Assert.Equal("Blocked", step.Check.Verdict);
        Assert.Equal("Blocked", result.Verdict);
    }

    [Fact]
    public async Task A_500_after_commit_keeps_the_database_evidence()
    {
        var result = await Run("mispost", modernFault: new Inject("REQ-2", ReplyFault.ServerError));
        var step = result.Steps[1];
        Assert.Equal((500, ""), (step.Modern.Status, step.Modern.Body));
        Assert.Contains("Expected HTTP 200, got 500.", step.Check.ModernViolations.Messages());
        Assert.Contains("PAY-B: expected owner ORD-B, found ORD-A.", step.Check.ModernViolations.Messages());
        Assert.Contains(step.Modern.ChangedKeys, x => x.Table == "Captures" && x.Operation == "I" && x.CurrentOwner == "ORD-A");
        Assert.Contains(new Allocation("ORD-B", 12500, 12500, 12500, 0), step.Check.ByOrder);
        Assert.Equal("Blocked", step.Check.Verdict);
        Assert.Equal("Blocked", result.Verdict);
    }

    [Fact]
    public async Task A_timeout_after_commit_is_blocked_on_database_evidence_alone()
    {
        var result = await Run("mispost", modernFault: new Inject("REQ-2", ReplyFault.Timeout));
        var step = result.Steps[1];
        Assert.Equal((0, ""), (step.Modern.Status, step.Modern.Body));
        Assert.StartsWith("TaskCanceledException: ", step.Modern.TransportError);
        Assert.Null(step.Check.ReceiptsMatch);
        // Nothing about the reply, only what the database proves.
        Assert.Equal(new[]
        {
            "PAY-B: expected owner ORD-B, found ORD-A.",
            "Unexpected I on Captures, owner none -> ORD-A."
        }, step.Check.ModernViolations.Messages());
        Assert.Equal("Blocked", step.Check.Verdict);
        Assert.Equal("Blocked", result.Verdict);
    }

    [Fact]
    public async Task A_timeout_after_a_correct_commit_is_inconclusive()
    {
        var result = await Run("clean", modernFault: new Inject("REQ-2", ReplyFault.Timeout));
        var step = result.Steps[1];
        Assert.Equal(0, step.Modern.Status);
        Assert.StartsWith("TaskCanceledException: ", step.Modern.TransportError);
        Assert.Empty(step.Check.ModernViolations);
        Assert.True(step.Check.StateMatches);
        Assert.Null(step.Check.ReceiptsMatch);
        Assert.Equal(new[] { "Passed", "Inconclusive", "Passed" }, result.Steps.Select(s => s.Check.Verdict));
        Assert.Equal("Inconclusive", result.Verdict);
    }

    [Fact]
    public async Task A_request_dropped_before_the_app_is_inconclusive_and_stops_the_run()
    {
        var report = await Experiment.RunAsync(fixture.Value, "checkout", "clean",
            new Inject("REQ-2", ReplyFault.DropWithoutForwarding));
        Assert.Null(report.Error);
        // REQ-3 is not replayed: modern never saw REQ-2, so its retry would be judged against the wrong state.
        Assert.Equal(new[] { "REQ-1", "REQ-2" }, report.Steps.Select(s => s.Request.RequestId));
        Assert.StartsWith("Stopped after REQ-2", report.Stopped);
        var step = report.Steps[1];
        Assert.Equal(0, step.Modern.Status);
        Assert.StartsWith("HttpRequestException: ", step.Modern.TransportError);
        Assert.Empty(step.Modern.ChangedKeys);
        Assert.Empty(step.Check.ModernViolations);
        Assert.Equal(new[] { "ORD-B: order not recorded.", "PAY-B: capture not recorded." }, step.Check.ModernMissingRows);
        Assert.Empty(step.Check.LegacyViolations);
        Assert.Equal("Inconclusive", step.Check.Verdict);
        Assert.Equal("Inconclusive", report.Verdict);
    }
}
