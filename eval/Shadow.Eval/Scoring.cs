namespace Shadow.Eval;

/// <summary>The ground truth for one mutant on one scenario: the requests where its behaviour differed.</summary>
public sealed record TruthRun(string Scenario, string[] DifferingSteps, string[] Examples);

/// <summary>What the frozen Shadow said about one mutant on one scenario.</summary>
public sealed record ShadowRun(string Scenario, string Verdict, string[] BlockedSteps, string[] Groups, string? Stopped, string? Error);

public sealed record Outcome(string Mutant, string Result, string? DetectedAt, string Note);

public static class Scoring
{
    public const string Detected = "detected", Missed = "missed", Inconclusive = "inconclusive", Equivalent = "equivalent";

    /// <summary>
    /// A mutant is detected only if Shadow blocks at a step where its behaviour actually differed,
    /// in any scenario. One that never differs is equivalent on this data and is not scored. One
    /// that differs but is not detected is inconclusive if Shadow could not finish judging a
    /// scenario where it differed, and missed otherwise.
    /// </summary>
    public static Outcome Classify(string mutant, IReadOnlyList<TruthRun> truth, IReadOnlyList<ShadowRun> shadow)
    {
        if (truth.All(t => t.DifferingSteps.Length == 0))
            return new Outcome(mutant, Equivalent, null, "It behaves exactly like the unmutated build on every scenario.");

        foreach (var t in truth)
        {
            var run = shadow.Single(s => s.Scenario == t.Scenario);
            var hit = t.DifferingSteps.FirstOrDefault(step => run.BlockedSteps.Contains(step));
            if (hit != null) return new Outcome(mutant, Detected, $"{t.Scenario} {hit}", "");
        }

        var differing = truth.Where(t => t.DifferingSteps.Length > 0)
            .Select(t => shadow.Single(s => s.Scenario == t.Scenario)).ToList();
        if (differing.Any(s => s.Verdict == "Inconclusive"))
            return new Outcome(mutant, Inconclusive, null, "Shadow could not finish judging a scenario where the mutant differed.");
        return new Outcome(mutant, Missed, null, shadow.Any(s => s.BlockedSteps.Length > 0)
            ? "Shadow blocked, but only at steps where the mutant did not differ."
            : "Shadow never blocked.");
    }
}
