using System.Text.Json;
using Shadow.Eval;
using Shadow.Runner;

var root = Lab.FindRoot();
return args.FirstOrDefault() switch
{
    "list" => List(root),
    "mutants" => await MutantsAsync(root),
    _ => Usage()
};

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
    Console.Error.WriteLine("Usage: dotnet run --project eval/Shadow.Eval -- list | mutants");
    return 64;
}

/// <summary>What happened to one candidate, in the seed's order. Build names a kept mutant's folder in eval/builds.</summary>
public sealed record Tried(int Order, string Operator, int Line, string Before, string After, string Status, string? Reason)
{
    public string? Build { get; init; }
}
