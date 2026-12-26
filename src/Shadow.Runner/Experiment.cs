using System.Text.Json;
using Shadow.Core;
using Shadow.Runner.Adapters;

namespace Shadow.Runner;

public sealed record Step(Checkout Request, Observation Legacy, Observation Modern, Assessment Check);
public sealed record Report(string Scenario, string Variant, string Verdict, Step[] Steps, string? Error);

public static class Experiment
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static readonly string[] Variants = ["clean", "mispost", "duplicate", "rounding", "no-gold", "missing-field"];

    public static async Task<Report> RunAsync(Lab lab, string scenario, string variant)
    {
        if (scenario is not ("checkout" or "gold") || !Variants.Contains(variant))
            throw new ArgumentException("Unknown scenario or variant.");
        var file = Path.Combine(lab.Root, "scenarios", scenario + ".json");
        var inputs = JsonSerializer.Deserialize<Checkout[]>(await File.ReadAllTextAsync(file), Json);
        if (inputs is not { Length: > 0 }) throw new InvalidDataException("Empty scenario.");
        List<Step> steps = [];
        try
        {
            await using var legacy = await lab.CreateAsync(false);
            await using var modern = await lab.CreateAsync(true, variant);
            var left = new TrackingReader(legacy.Connection, new LegacyProjection());
            var right = new TrackingReader(modern.Connection, new ModernProjection());
            var initial = await left.StartAsync();
            var candidate = await right.StartAsync();
            if (!initial.Equivalent(candidate) || !initial.Equivalent(State.Empty))
                throw new InvalidDataException("Seed mismatch. Expected two empty ledgers.");

            var rules = new Rules();
            foreach (var input in inputs)
            {
                var a = await legacy.CheckoutAsync(input);
                var old = await left.AfterAsync(a.Status, a.Receipt);
                var b = await modern.CheckoutAsync(input);
                var next = await right.AfterAsync(b.Status, b.Receipt);
                steps.Add(new Step(input, old, next, rules.Check(input, old, next)));
            }
        }
        catch (Exception ex)
        {
            return new(scenario, variant, steps.Any(s => s.Check.Verdict == "Blocked") ? "Blocked" : "Inconclusive",
                steps.ToArray(), ex.GetType().Name + ": " + ex.Message);
        }
        return new(scenario, variant, steps.All(s => s.Check.Verdict == "Passed") ? "Passed" : "Blocked",
            steps.ToArray(), null);
    }
}
