namespace Shadow.Core;

// Turns what Rules found into a classification for each step, tracks each violation from step
// to step, and summarises a run. It never looks at the targets, only at the assessments.
public static class Classifier
{
    // A proven modern violation blocks even when legacy's evidence is incomplete. Every other
    // class needs the evidence it claims: "fixed" and "passed" need modern's reply, and "passed"
    // and "needs review" also need legacy's.
    public static string Classify(Assessment a)
    {
        var legacyViolates = a.LegacyViolations.Length != 0;
        if (a.ModernViolations.Length != 0)
            return legacyViolates ? StepClass.SharedViolation : StepClass.MigrationRegression;
        if (!a.ModernReplied) return StepClass.Inconclusive;
        if (legacyViolates) return StepClass.LegacyDefectFixed;
        if (!a.LegacyReplied) return StepClass.Inconclusive;
        // Both sides satisfy the contract yet differ: the rules do not cover that difference.
        if (a.ReceiptsMatch == false || !a.StateMatches) return StepClass.NeedsReview;
        return StepClass.Passed;
    }

    // A fixed legacy defect never blocks. An unexplained difference (NeedsReview) does.
    public static string VerdictOf(string classification) => classification switch
    {
        StepClass.MigrationRegression or StepClass.SharedViolation or StepClass.NeedsReview => "Blocked",
        StepClass.Inconclusive => "Inconclusive",
        _ => "Passed"
    };

    // Marks each violation New or Persisting by comparing fingerprints with the previous step,
    // side by side. Each step checks the full ledger, so a state defect shows up again at every
    // later step. Event rules describe that step's reply or writes, so they are always New.
    public static Assessment Track(Assessment current, Assessment? previous) => current with
    {
        LegacyViolations = Mark(current.LegacyViolations, previous?.LegacyViolations),
        ModernViolations = Mark(current.ModernViolations, previous?.ModernViolations)
    };

    private static Violation[] Mark(Violation[] now, Violation[]? before)
    {
        var seen = (before ?? []).Select(v => v.Fingerprint).ToHashSet();
        return now.Select(v => v with
        {
            Persistence = !RuleId.Events.Contains(v.Rule) && seen.Contains(v.Fingerprint) ? Violation.Persisting : Violation.New
        }).ToArray();
    }

    public static Summary Summarize(IReadOnlyList<Step> steps)
    {
        var counts = StepClass.All.ToDictionary(c => c, c => steps.Count(s => s.Check.Classification == c));

        // Grouping keeps the order of first appearance.
        var issues = steps
            .SelectMany(s => s.Check.LegacyViolations.Concat(s.Check.ModernViolations)
                .Select(v => (Step: s.Request.RequestId, Violation: v)))
            .GroupBy(x => x.Violation.Fingerprint)
            .Select(g =>
            {
                var first = g.First().Violation;
                var seenAt = g.Select(x => x.Step).Distinct().ToArray();
                var orders = g.SelectMany(x => x.Violation.Orders).Distinct().Order(StringComparer.Ordinal).ToArray();
                return new Issue(g.Key, first.Side, first.Rule, first.Key, first.Field, first.Expected, first.Actual,
                    first.Message, seenAt[0], seenAt[^1], seenAt.Length, orders);
            })
            .ToArray();

        // Issues are already in order of first appearance, so each group's first issue is its earliest.
        var groups = issues.GroupBy(i => i.Group)
            .Select(g =>
            {
                var first = g.First();
                return new IssueGroup(g.Key, first.Side, first.Rule, first.Field, g.Select(i => i.Key).ToArray(),
                    g.Count(), first.FirstStep, first.Message);
            })
            .ToArray();

        var fixedInModern = steps.Where(s => s.Check.Classification == StepClass.LegacyDefectFixed)
            .SelectMany(s => s.Check.LegacyViolations).Select(v => v.Fingerprint).Distinct().ToArray();
        var affected = issues.SelectMany(i => i.Orders).Distinct().Order(StringComparer.Ordinal).ToArray();
        var byOrder = steps.Count == 0 ? [] : steps[^1].Check.ByOrder;
        return new Summary(counts, groups, issues, affected, byOrder, fixedInModern, CentsTotals.Of(byOrder));
    }
}
