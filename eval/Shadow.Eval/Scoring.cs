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

    /// <summary>
    /// The one-sided 95% lower bound on the detection rate after `detected` of `scored` mutants:
    /// the rate at which seeing that many or more would happen only 5% of the time (Clopper-Pearson).
    /// With every mutant detected it is 0.05 to the power 1/scored.
    /// </summary>
    public static double LowerBound(int detected, int scored)
    {
        if (detected == 0 || scored == 0) return 0;
        double low = 0, high = 1;
        for (var i = 0; i < 100; i++)
        {
            var p = (low + high) / 2;
            if (AtLeast(detected, scored, p) < 0.05) low = p; else high = p;
        }
        return low;
    }

    // The chance of at least k successes in n tries with rate p.
    private static double AtLeast(int k, int n, double p)
    {
        double sum = 0;
        for (var i = k; i <= n; i++) sum += Choose(n, i) * Math.Pow(p, i) * Math.Pow(1 - p, n - i);
        return sum;
    }

    private static double Choose(int n, int k)
    {
        double result = 1;
        for (var i = 1; i <= k; i++) result = result * (n - k + i) / i;
        return result;
    }
}
