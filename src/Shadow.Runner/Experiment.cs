using System.Text.Json;
using Shadow.Core;
using Shadow.Runner.Adapters;

namespace Shadow.Runner;

public sealed record Step(Checkout Request, Observation Legacy, Observation Modern, Assessment Check);
// Stopped says why the run ended before its last request because evidence was missing.
// Error records a failure of Shadow itself, which also ends the run early.
public sealed record Report(string Scenario, string Variant, string Verdict, Step[] Steps,
    string? Stopped, string? Error);

public static class Experiment
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static readonly string[] Variants = ["clean", "mispost", "duplicate", "rounding", "no-gold", "missing-field"];

    // `modernIntercept` is for tests: it injects faults between Shadow and the modern app.
    public static async Task<Report> RunAsync(Lab lab, string scenario, string variant,
        DelegatingHandler? modernIntercept = null)
    {
        if (scenario is not ("checkout" or "gold") || !Variants.Contains(variant))
            throw new ArgumentException("Unknown scenario or variant.");
        var file = Path.Combine(lab.Root, "scenarios", scenario + ".json");
        var inputs = JsonSerializer.Deserialize<Checkout[]>(await File.ReadAllTextAsync(file), Json);
        if (inputs is not { Length: > 0 }) throw new InvalidDataException("Empty scenario.");
        List<Step> steps = [];
        string? stopped = null;
        try
        {
            await using var legacy = await lab.CreateAsync(false);
            await using var modern = await lab.CreateAsync(true, variant, modernIntercept);
            var left = new TrackingReader(legacy.Connection, new LegacyProjection());
            var right = new TrackingReader(modern.Connection, new ModernProjection());
            var initial = await left.StartAsync();
            var candidate = await right.StartAsync();
            if (!initial.Equivalent(candidate) || !initial.Equivalent(State.Empty))
                throw new InvalidDataException("Seed mismatch. Expected two empty ledgers.");

            // CheckoutAsync never throws on what a target sends back, so both databases are read
            // and a step is recorded for every request. The run stops early only when Shadow
            // itself fails, such as on an unreadable database or a lost Change Tracking window,
            // or when missing evidence leaves later steps nothing reliable to be judged against.
            var rules = new Rules();
            foreach (var input in inputs)
            {
                var old = await left.AfterAsync(await legacy.CheckoutAsync(input));
                var next = await right.AfterAsync(await modern.CheckoutAsync(input));
                var check = rules.Check(input, old, next);
                steps.Add(new Step(input, old, next, check));
                // The request may never have arrived, or its write may land later. Either way the
                // ledger no longer matches what later requests assume.
                if (check.HasMissingRows())
                {
                    stopped = $"Stopped after {input.RequestId}: a reply was lost and the rows that request " +
                        "should have written are missing, so later steps cannot be judged.";
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            // Shadow itself failed, so the run stopped early. A violation already proven still blocks.
            var verdict = RunVerdict(Verdicts(steps)) == "Blocked" ? "Blocked" : "Inconclusive";
            return new(scenario, variant, verdict, steps.ToArray(), null, ex.GetType().Name + ": " + ex.Message);
        }
        return new(scenario, variant, RunVerdict(Verdicts(steps)), steps.ToArray(), stopped, null);
    }

    // Any Blocked step blocks the run. Otherwise any Inconclusive step makes it Inconclusive.
    public static string RunVerdict(IReadOnlyCollection<string> stepVerdicts) =>
        stepVerdicts.Contains("Blocked") ? "Blocked"
        : stepVerdicts.Contains("Inconclusive") ? "Inconclusive"
        : "Passed";

    private static string[] Verdicts(List<Step> steps) => steps.Select(s => s.Check.Verdict).ToArray();
}
