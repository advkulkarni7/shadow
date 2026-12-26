using Shadow.Eval;

namespace Shadow.Tests;

// The ground truth and the scoring rule, without a database.
public sealed class EvaluationTests
{
    [Fact]
    public void A_reply_keeps_generated_fields_present_but_masks_their_values()
    {
        var one = GroundTruth.NormalizeReply(200, """{"orderId":"ORD-A","receiptId":"1f0e","processedAtUtc":"2026-12-26T09:00:00Z"}""");
        var two = GroundTruth.NormalizeReply(200, """{"processedAtUtc":"2027-01-01T00:00:00Z","receiptId":"9a9a","orderId":"ORD-A"}""");
        Assert.Equal(one, two); // Generated values and key order do not matter.
        Assert.Equal("""200 {"orderId":"ORD-A","processedAtUtc":"(generated)","receiptId":"(generated)"}""", one);
        Assert.NotEqual(one, GroundTruth.NormalizeReply(200, """{"orderId":"ORD-A","processedAtUtc":"x"}""")); // presence still counts
        Assert.NotEqual(one, GroundTruth.NormalizeReply(409, """{"orderId":"ORD-A","receiptId":"1","processedAtUtc":"2"}"""));
        Assert.Equal("400 ", GroundTruth.NormalizeReply(400, ""));
        Assert.Equal("500 <html>oops</html>", GroundTruth.NormalizeReply(500, "<html>oops</html>"));
    }

    [Fact]
    public void A_database_change_counts_duplicates_and_shows_an_update_as_removed_plus_added()
    {
        var (added, removed) = GroundTruth.Delta(["A", "B"], ["A", "B2", "C", "C"]);
        Assert.Equal(new[] { "B2", "C", "C" }, added);
        Assert.Equal(new[] { "B" }, removed);
        var (none, gone) = GroundTruth.Delta(["A", "A"], ["A", "A"]);
        Assert.Empty(none);
        Assert.Empty(gone);
    }

    [Fact]
    public void A_row_drops_its_primary_key_and_names_what_its_foreign_key_points_to()
    {
        var row = new Dictionary<string, string> { ["Id"] = "7a1b", ["PurchaseId"] = "0f0e", ["PaymentId"] = "PAY-B", ["AmountCents"] = "12500" };
        var text = GroundTruth.RowText("Captures", row, new HashSet<string> { "Id" },
            new Dictionary<string, (string, string)> { ["PurchaseId"] = ("Purchases", "Id") },
            (table, column, value) => table == "Purchases" && column == "Id" && value == "0f0e" ? "Code=ORD-A" : "?");
        Assert.Equal("Captures(AmountCents=12500, PaymentId=PAY-B, PurchaseId->Code=ORD-A)", text);
    }

    [Fact]
    public void Differences_are_found_per_request_in_the_reply_and_in_the_database()
    {
        Observed[] baseline = [new("REQ-1", "200 A", ["row A"], []), new("REQ-2", "200 B", ["row B"], [])];
        Observed[] mutant = [new("REQ-1", "200 A", ["row A"], []), new("REQ-2", "200 B", ["row B on A"], [])];
        var found = GroundTruth.Compare(baseline, mutant);
        Assert.Equal(new[] { "REQ-2" }, found.Select(d => d.RequestId));
        Assert.StartsWith("database change was +[row B on A]", found[0].What);
        Assert.Empty(GroundTruth.Compare(baseline, baseline));
    }

    private static TruthRun Truth(string scenario, params string[] differing) => new(scenario, differing, []);
    private static ShadowRun Shadow(string scenario, string verdict, params string[] blocked) => new(scenario, verdict, blocked, [], null, null);

    [Fact]
    public void A_mutant_is_detected_only_where_its_behaviour_differed()
    {
        var detected = Scoring.Classify("M01", [Truth("checkout"), Truth("gold", "REQ-5")],
            [Shadow("checkout", "Passed"), Shadow("gold", "Blocked", "REQ-5")]);
        Assert.Equal((Scoring.Detected, "gold REQ-5"), (detected.Result, detected.DetectedAt));

        var elsewhere = Scoring.Classify("M02", [Truth("checkout", "REQ-3")], [Shadow("checkout", "Blocked", "REQ-2")]);
        Assert.Equal(Scoring.Missed, elsewhere.Result);
        Assert.Contains("only at steps where the mutant did not differ", elsewhere.Note);

        var silent = Scoring.Classify("M03", [Truth("checkout", "REQ-3")], [Shadow("checkout", "Passed")]);
        Assert.Equal((Scoring.Missed, "Shadow never blocked."), (silent.Result, silent.Note));
    }

    [Fact]
    public void A_mutant_that_never_differs_is_equivalent_and_one_shadow_could_not_judge_is_inconclusive()
    {
        Assert.Equal(Scoring.Equivalent,
            Scoring.Classify("M04", [Truth("checkout"), Truth("gold")], [Shadow("checkout", "Passed"), Shadow("gold", "Passed")]).Result);
        Assert.Equal(Scoring.Inconclusive,
            Scoring.Classify("M05", [Truth("checkout", "REQ-2")], [Shadow("checkout", "Inconclusive")]).Result);
    }
}
