using System.Text.Json;
using Shadow.Eval;
using Shadow.Runner;

var root = Lab.FindRoot();
return args.FirstOrDefault() switch
{
    "list" => List(root),
    "mutants" => await MutantsAsync(root),
    "truth" => await TruthAsync(root),
    _ => Usage()
};

// The ground truth, recorded before Shadow sees any mutant. Replays every scenario against the
// unmutated build and against each kept mutant, and writes where each mutant's behaviour differs
// to eval/results/truth.json. Shadow's adapters and rules are not involved.
static async Task<int> TruthAsync(string root)
{
    var kept = Kept(root);
    await using var lab = await Lab.OpenAsync();
    var baseline = Builds.Folder(root, "baseline");

    Dictionary<string, Observed[]> reference = [];
    foreach (var scenario in Evaluation.Scenarios)
    {
        var file = Scenarios.PathOf(root, scenario);
        reference[scenario] = await GroundTruth.ReplayAsync(lab, baseline, file);
        // Two runs of the same build must match, or the comparison itself would be at fault.
        var again = GroundTruth.Compare(reference[scenario], await GroundTruth.ReplayAsync(lab, baseline, file));
        if (again.Count > 0)
            throw new InvalidDataException($"Two runs of the unmutated build differ on {scenario}: {again[0].RequestId} {again[0].What}");
        Console.WriteLine($"baseline {scenario}: {reference[scenario].Length} requests, a second run matches");
    }

    List<MutantTruth> results = [];
    foreach (var mutant in kept)
    {
        List<TruthRun> runs = [];
        foreach (var scenario in Evaluation.Scenarios)
        {
            var seen = await GroundTruth.ReplayAsync(lab, Builds.Folder(root, mutant.Build!), Scenarios.PathOf(root, scenario));
            var differences = GroundTruth.Compare(reference[scenario], seen);
            runs.Add(new TruthRun(scenario, differences.Select(d => d.RequestId).Distinct().ToArray(),
                differences.Take(3).Select(d => $"{d.RequestId}: {d.What}").ToArray()));
        }
        results.Add(new MutantTruth(mutant.Status, mutant.Operator, mutant.Line, mutant.Before, mutant.After, runs.ToArray()));
        Console.WriteLine($"{mutant.Status}: " + string.Join(", ", runs.Select(r => $"{r.Scenario} differs at {r.DifferingSteps.Length}")));
    }
    await Evaluation.WriteAsync(root, "truth.json", new
    {
        method = "Each scenario replayed against the unmutated build and each mutant, comparing every reply " +
                 "(receiptId and processedAtUtc masked) and every request's database change (primary keys dropped, " +
                 "foreign keys translated to the referenced row's business key). Two runs of the unmutated build matched.",
        mutants = results,
    });
    return 0;
}

static List<Tried> Kept(string root) =>
    JsonSerializer.Deserialize<List<Tried>>(File.ReadAllText(Path.Combine(root, "eval", "mutants", "candidates.json")), Evaluation.Json)!
        .Where(t => t.Build != null).ToList();

// Prints every candidate in the seed's order without building anything.
static int List(string root)
{
    var plan = MutationPlan.Read(root);
    var lines = Mutation.ReadLines(File.ReadAllText(Path.Combine(root, plan.File)));
    var ordered = Mutation.InSeedOrder(Mutation.Enumerate(lines, plan), plan.Seed);
    for (var n = 0; n < ordered.Count; n++)
        Console.WriteLine($"#{n + 1,-3} {ordered[n].Operator,-9} line {ordered[n].Line,-3} {ordered[n].After.Replace("\n", " / ")}");
    return 0;
}

// The mutation script. Reads the fixed plan, lists every candidate in the seed's order, and
// builds and starts them one by one until `keep` have passed. Candidates that do not build or
// do not start are invalid and never scored. Writes eval/mutants/: a patch per kept mutant and
// candidates.json with every candidate's fate.
static async Task<int> MutantsAsync(string root)
{
    var plan = MutationPlan.Read(root);
    var lines = Mutation.ReadLines(await File.ReadAllTextAsync(Path.Combine(root, plan.File)));
    var ordered = Mutation.InSeedOrder(Mutation.Enumerate(lines, plan), plan.Seed);
    Console.WriteLine($"{ordered.Count} candidates; keeping the first {plan.Keep} that build and start.");

    var folder = Directory.CreateDirectory(Path.Combine(root, "eval", "mutants")).FullName;
    foreach (var old in Directory.EnumerateFiles(folder)) File.Delete(old);
    await using var lab = await Lab.OpenAsync();

    // The unmutated source goes through the same steps, so every mutant is compared with a twin build.
    if (await BuildAndStartAsync(root, lab, "baseline", Mutation.Join(lines)) is { } failure)
        throw new InvalidOperationException("The unmutated baseline failed: " + failure);

    List<Tried> tried = [];
    var kept = 0;
    for (var n = 0; n < ordered.Count; n++)
    {
        var c = ordered[n];
        if (kept == plan.Keep)
        {
            tried.Add(new Tried(n + 1, c.Operator, c.Line, c.Before, c.After, "not used", null));
            continue;
        }
        var name = $"c{n + 1:D3}";
        var problem = await BuildAndStartAsync(root, lab, name, Mutation.Apply(lines, c));
        if (problem != null)
        {
            tried.Add(new Tried(n + 1, c.Operator, c.Line, c.Before, c.After, "invalid", problem));
            Console.WriteLine($"#{n + 1,-3} {c.Operator,-9} line {c.Line,-3} invalid: {problem}");
            continue;
        }
        var id = $"M{++kept:D2}";
        await File.WriteAllTextAsync(Path.Combine(folder, id + ".patch"), Mutation.Patch(plan.File, lines, c));
        tried.Add(new Tried(n + 1, c.Operator, c.Line, c.Before, c.After, id, null) { Build = name });
        Console.WriteLine($"#{n + 1,-3} {c.Operator,-9} line {c.Line,-3} kept as {id}: {c.After}");
    }
    if (kept < plan.Keep) throw new InvalidOperationException($"Only {kept} candidates built and started.");
    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };
    await File.WriteAllTextAsync(Path.Combine(folder, "candidates.json"), JsonSerializer.Serialize(tried, options) + "\n");
    return 0;
}

// Null when the build succeeds and the app starts and reports READY; otherwise why not.
static async Task<string?> BuildAndStartAsync(string root, Lab lab, string name, string program)
{
    if (await Builds.BuildAsync(root, name, program) is { } error) return "does not build: " + error;
    try
    {
        await using (await lab.CreateAsync(true, "clean", candidate: Builds.Folder(root, name))) { }
        return null;
    }
    catch (Exception ex)
    {
        return "does not start: " + ex.Message;
    }
}

static int Usage()
{
    Console.Error.WriteLine("Usage: dotnet run --project eval/Shadow.Eval -- list | mutants | truth");
    return 64;
}

/// <summary>The ground truth for one kept mutant.</summary>
public sealed record MutantTruth(string Id, string Operator, int Line, string Before, string After, TruthRun[] Scenarios);

public static class Evaluation
{
    public static readonly string[] Scenarios = ["checkout", "gold", "sample-100"];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };

    public static async Task WriteAsync(string root, string name, object value)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "eval", "results")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, name), JsonSerializer.Serialize(value, Json) + "\n");
    }
}

/// <summary>What happened to one candidate, in the seed's order. Build names a kept mutant's folder in eval/builds.</summary>
public sealed record Tried(int Order, string Operator, int Line, string Before, string After, string Status, string? Reason)
{
    public string? Build { get; init; }
}
