using Microsoft.Data.SqlClient;
using Shadow.Core;
using Shadow.Runner;
using Shadow.Runner.Adapters;
using System.Net;
using System.Net.Http.Json;

namespace Shadow.Tests;

public sealed class SqlLab : IAsyncLifetime
{
    public Lab Value { get; private set; } = null!;
    public async Task InitializeAsync() => Value = await Lab.OpenAsync();
    public async Task DisposeAsync()
    {
        if (Value != null) await Value.DisposeAsync();
    }
}

[Trait("Category", "Integration")]
public sealed partial class SqlTests(SqlLab fixture) : IClassFixture<SqlLab>
{
    private static readonly Checkout Order = new("REQ-1", "ORD-A", "CUS-A", "PAY-A", "Standard", 12500, "Ada Okafor");

    // Every run must finish without a Shadow failure and keep one step per request.
    private async Task<Report> Run(string variant, string scenario = "checkout", DelegatingHandler? modernFault = null)
    {
        var report = await Experiment.RunAsync(fixture.Value, scenario, variant, modernFault);
        Assert.Null(report.Error);
        // One step per request, after step 0 when the scenario has a history to migrate.
        var loaded = Load(scenario);
        Assert.Equal(loaded.Requests.Length + (loaded.History.Length > 0 ? 1 : 0), report.Steps.Length);
        Assert.All(report.Steps, s => Assert.Empty(s.Check.LegacyViolations));
        return report;
    }

    private Scenario Load(string scenario) => Scenarios.Read(File.ReadAllText(Scenarios.PathOf(fixture.Value.Root, scenario)));

    private Checkout[] Requests(string scenario) => Load(scenario).Requests;

    [Fact]
    public async Task Clean_has_two_distinct_physical_models_and_an_idempotent_retry()
    {
        var result = await Run("clean");
        Assert.Equal("Passed", result.Verdict);
        Assert.Single(result.Steps[0].Legacy.ChangedKeys);
        // Modern writes a purchase, a capture, and the order ID and payment ID in its idempotency table.
        Assert.Equal(new[] { "Captures", "IdempotencyKeys", "IdempotencyKeys", "Purchases" },
            result.Steps[0].Modern.ChangedKeys.Select(k => k.Table).Order(StringComparer.Ordinal));
        Assert.All(result.Steps, step =>
        {
            Assert.True(step.Check.StateMatches);
            Assert.True(step.Check.ReceiptsMatch);
        });
        Assert.Empty(result.Steps[2].Legacy.ChangedKeys);
        Assert.Empty(result.Steps[2].Modern.ChangedKeys);
        Assert.Equal(25000, result.Steps[2].Modern.State.TotalCents);
    }

    [Fact]
    public async Task Misposted_payment_exposes_the_unrequested_recipient_despite_equal_totals()
    {
        var result = await Run("mispost");
        var step = result.Steps[1];
        Assert.Equal("Blocked", result.Verdict);
        Assert.True(step.Check.ReceiptsMatch);
        Assert.False(step.Check.StateMatches);
        Assert.Equal(25000, step.Legacy.State.TotalCents);
        Assert.Equal(25000, step.Modern.State.TotalCents);
        Assert.Equal(2, step.Modern.State.Captures.Length);
        Assert.Contains(new Allocation("ORD-A", 12500, 12500, 12500, 25000), step.Check.ByOrder);
        Assert.Contains(new Allocation("ORD-B", 12500, 12500, 12500, 0), step.Check.ByOrder);
        Assert.Contains(step.Modern.ChangedKeys, x => x.Table == "Captures" &&
            x.Operation == "I" && x.CurrentOwner == "ORD-A");
        Assert.Contains(step.Check.ModernViolations, x => x.Message.Contains("expected owner ORD-B, found ORD-A"));
        Assert.Empty(result.Steps[2].Modern.ChangedKeys);
    }

    [Fact]
    public async Task Duplicate_is_a_separate_regression_first_seen_on_the_retry()
    {
        var result = await Run("duplicate");
        Assert.Equal("Passed", result.Steps[1].Check.Verdict);
        var retry = result.Steps[2];
        Assert.True(retry.Check.ReceiptsMatch);
        Assert.Equal(25000, retry.Legacy.State.TotalCents);
        Assert.Equal(37500, retry.Modern.State.TotalCents);
        Assert.Single(retry.Modern.ChangedKeys);
        Assert.Contains(retry.Check.ModernViolations, x => x.Message.Contains("found 2"));
        Assert.Equal("Blocked", result.Verdict);
    }

    [Theory]
    [InlineData("clean", 904, 9000, "Passed")]
    [InlineData("rounding", 905, 9000, "Blocked")]
    [InlineData("no-gold", 1005, 10000, "Blocked")]
    public async Task Half_cent_and_whole_dollar_gold_orders(string variant, int first, int second, string verdict)
    {
        var result = await Run(variant, "gold");
        Assert.Equal(verdict, result.Verdict);
        Assert.Equal(first, result.Steps[0].Modern.State.TotalCents);
        Assert.Equal(first + second, result.Steps[1].Modern.State.TotalCents);
        Assert.Equal(9904, result.Steps[1].Legacy.State.TotalCents);
    }

    [Fact]
    public async Task Missing_field_fails_even_when_balances_are_correct()
    {
        var result = await Run("missing-field");
        Assert.Equal("Blocked", result.Verdict);
        Assert.All(result.Steps, x =>
        {
            Assert.True(x.Check.StateMatches);
            Assert.False(x.Check.ReceiptsMatch);
            Assert.False(x.Modern.Receipt.TryGetProperty("customerId", out _));
        });
    }

    [Fact]
    public async Task Ownership_and_deleted_keys_survive_snapshot_changes_and_coverage_loss_fails_closed()
    {
        await using var target = await fixture.Value.CreateAsync(true);
        var reader = new TrackingReader(target.Connection, new ModernProjection());
        await reader.StartAsync();
        var reply = await target.CheckoutAsync(Order);
        await reader.AfterAsync(reply);
        var other = Order with { OrderId = "ORD-B", PaymentId = "PAY-B", RequestId = "R2" };
        await reader.AfterAsync(await target.CheckoutAsync(other));

        // Change only rows in this test's disposable SQL database.
        await using var db = new SqlConnection(target.Connection);
        await db.OpenAsync();
        await Execute("UPDATE dbo.Captures SET PurchaseId=(SELECT Id FROM dbo.Purchases WHERE Code='ORD-A') WHERE PaymentId='PAY-B'");
        var moved = Assert.Single((await reader.AfterAsync(reply)).ChangedKeys);
        Assert.Equal(("U", "ORD-B", "ORD-A"), (moved.Operation, moved.PreviousOwner, moved.CurrentOwner));
        await Execute("DELETE FROM dbo.Captures WHERE PaymentId='PAY-B'");
        var deleted = Assert.Single((await reader.AfterAsync(reply)).ChangedKeys);
        Assert.Equal("D", deleted.Operation);
        Assert.Equal("ORD-A", deleted.PreviousOwner);
        Assert.Null(deleted.CurrentOwner);
        await Execute("ALTER TABLE dbo.Captures DISABLE CHANGE_TRACKING");
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.AfterAsync(reply));

        async Task Execute(string text)
        {
            await using var cmd = new SqlCommand(text, db);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invalid_input_and_conflicting_reuse_never_write(bool modern)
    {
        await using var target = await fixture.Value.CreateAsync(modern);
        var reader = new TrackingReader(target.Connection, modern ? new ModernProjection() : new LegacyProjection());
        await reader.StartAsync();
        var original = await target.CheckoutAsync(Order);
        await reader.AfterAsync(original);
        using var conflict = await target.Http.PostAsJsonAsync("/checkout", Order with { SubtotalCents = 1 });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var invalid = await target.Http.PostAsJsonAsync("/checkout", Order with { SubtotalCents = -1 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var after = await reader.AfterAsync(original);
        Assert.Empty(after.ChangedKeys);
        Assert.Equal(12500, after.State.TotalCents);
    }
}
