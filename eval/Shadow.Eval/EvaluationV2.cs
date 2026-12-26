using System.Text.Json;
using Shadow.Core;
using Shadow.Runner;

namespace Shadow.Eval;

/// <summary>What happened to one V2 candidate, in the seed's order. Build names a kept mutant's folder in eval/builds.</summary>
public sealed record TriedV2(int Order, string File, string Operator, int Line, string Before, string After, string Status, string? Reason)
{
    public string? Build { get; init; }
}

/// <summary>A V1 equivalent mutant ported to the V2 code: the same change at the same logical site.</summary>
public sealed record PortedMutant(string Id, string V1, string File, string[] Before, string[] After, string Why);

public sealed record MutantTruthV2(string Id, string File, string Operator, int Line, string Before, string After, TruthRun[] Scenarios);

public sealed record MutantScoreV2(string Id, string File, string Operator, int Line, string After, Outcome Outcome, ShadowRunV2[] Runs);

/// <summary>Shadow's run of one mutant on one scenario, with the stricter checks.</summary>
public sealed record ShadowRunV2(ShadowRun Run, string? FirstDifference, string? FirstBlock, int NewWhereNotDiffering,
    int PersistingWhereNotDiffering);

/// <summary>
/// The second evaluation, run in this order: list, mutants, truth, score, then the ported V1
/// mutants with blind-spot. Results go to eval/v2/; builds and full reports stay in the ignored
/// eval/builds and eval/reports folders.
/// </summary>
public static class EvaluationV2
{
    public static readonly string[] Scenarios = ["checkout", "gold", "rejects", "names", "failures", "cutover", "sample-100"];
    public const string BaselineModern = "v2-baseline-modern", BaselineMigrator = "v2-baseline-migrator";
    private const string Modern = "src/Northstar.Modern/Program.cs";

    private static readonly JsonSerializerOptions Json = Evaluation.Json;

    private static string Folder(string root, string name) => Directory.CreateDirectory(Path.Combine(root, "eval", "v2", name)).FullName;

    private static T Load<T>(string root, string folder, string file) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(root, "eval", "v2", folder, file)), Json)!;

    private static async Task Save(string root, string folder, string file, object value) =>
        await File.WriteAllTextAsync(Path.Combine(Folder(root, folder), file), JsonSerializer.Serialize(value, Json) + "\n");

    // ---- list and mutants ----

    public static int List(string root)
    {
        var ordered = MutationV2.InSeedOrder(root, MutationPlanV2.Read(root));
        for (var n = 0; n < ordered.Count; n++)
        {
            var (file, c) = (ordered[n].File, ordered[n].Candidate);
            Console.WriteLine($"#{n + 1,-3} {MutationV2.ProjectOf(file),-18} {c.Operator,-9} line {c.Line,-3} {c.After.Replace("\n", " / ")}");
        }
        return 0;
    }

    /// <summary>
    /// Builds the unmutated twins, then builds and starts the candidates in the seed's order until
    /// `keep` have done both. A modern candidate starts when its app reports READY; a migrator
    /// candidate when it runs to the end on empty databases. Writes eval/v2/mutants/.
    /// </summary>
    public static async Task<int> MutantsAsync(string root)
    {
        var plan = MutationPlanV2.Read(root);
        var ordered = MutationV2.InSeedOrder(root, plan);
        Console.WriteLine($"{ordered.Count} candidates; keeping the first {plan.Keep} that build and start.");
        var folder = Folder(root, "mutants");
        foreach (var old in Directory.EnumerateFiles(folder)) File.Delete(old);
        await using var lab = await Lab.OpenAsync();

        foreach (var (name, file) in new[] { (BaselineModern, Modern), (BaselineMigrator, "src/Northstar.Migrator/Program.cs") })
            if (await BuildAndStartAsync(root, lab, name, file, Mutation.Join(MutationV2.Lines(root, file))) is { } failure)
                throw new InvalidOperationException($"The unmutated {name} failed: {failure}");

        List<TriedV2> tried = [];
        var kept = 0;
        for (var n = 0; n < ordered.Count; n++)
        {
            var (file, c) = (ordered[n].File, ordered[n].Candidate);
            if (kept == plan.Keep)
            {
                tried.Add(new TriedV2(n + 1, file, c.Operator, c.Line, c.Before, c.After, "not used", null));
                continue;
            }
            var lines = MutationV2.Lines(root, file);
            var name = $"v2-c{n + 1:D3}";
            if (await BuildAndStartAsync(root, lab, name, file, Mutation.Apply(lines, c)) is { } problem)
            {
                tried.Add(new TriedV2(n + 1, file, c.Operator, c.Line, c.Before, c.After, "invalid", problem));
                Console.WriteLine($"#{n + 1,-3} {c.Operator,-9} {MutationV2.ProjectOf(file)} line {c.Line,-3} invalid: {problem}");
                continue;
            }
            var id = $"M{++kept:D2}";
            await File.WriteAllTextAsync(Path.Combine(folder, id + ".patch"), Mutation.Patch(file, lines, c));
            tried.Add(new TriedV2(n + 1, file, c.Operator, c.Line, c.Before, c.After, id, null) { Build = name });
            Console.WriteLine($"#{n + 1,-3} {c.Operator,-9} {MutationV2.ProjectOf(file)} line {c.Line,-3} kept as {id}: {c.After}");
        }
        if (kept < plan.Keep) throw new InvalidOperationException($"Only {kept} candidates built and started.");
        await Save(root, "mutants", "candidates.json", tried);
        return 0;
    }

    private static async Task<string?> BuildAndStartAsync(string root, Lab lab, string name, string file, string program)
    {
        var project = MutationV2.ProjectOf(file);
        if (await Builds.BuildAsync(root, name, program, project) is { } error) return "does not build: " + error;
        try
        {
            if (project == "Northstar.Modern")
            {
                await using (await lab.CreateAsync(true, "clean", candidate: Builds.Folder(root, name))) { }
                return null;
            }
            await using var legacy = await lab.CreateAsync(false);
            await using var modern = await lab.CreateAsync(true);
            var run = await lab.MigrateAsync(legacy.Connection, modern.Connection, "clean", Builds.Folder(root, name));
            return run.TransportError is null && run.Status == 0 ? null : $"does not run: exit {run.Status} {run.TransportError}";
        }
        catch (Exception ex)
        {
            return "does not start: " + ex.Message;
        }
    }

    // ---- the ground truth ----

    /// <summary>The builds a mutant runs with: its own for the file it changes, the unmutated twin for the other.</summary>
    private static (string Modern, string Migrator) BuildsFor(string root, string file, string build) =>
        file == Modern
            ? (Builds.Folder(root, build), Builds.Folder(root, BaselineMigrator))
            : (Builds.Folder(root, BaselineModern), Builds.Folder(root, build));

    /// <summary>
    /// Recorded before Shadow sees any mutant. Replays every scenario against the unmutated twins,
    /// twice, and against each mutant, and writes where each mutant's behaviour differs.
    /// </summary>
    public static async Task<int> TruthAsync(string root, IReadOnlyList<(string Id, string File, string Operator, int Line,
        string Before, string After, string Build)> mutants, string output)
    {
        await using var lab = await Lab.OpenAsync();
        var (modern, migrator) = (Builds.Folder(root, BaselineModern), Builds.Folder(root, BaselineMigrator));
        Dictionary<string, Observed[]> reference = [];
        foreach (var scenario in Scenarios)
        {
            var file = Shadow.Runner.Scenarios.PathOf(root, scenario);
            reference[scenario] = await GroundTruth.ReplayAsync(lab, modern, file, migrator);
            var again = GroundTruth.Compare(reference[scenario], await GroundTruth.ReplayAsync(lab, modern, file, migrator));
            if (again.Count > 0)
                throw new InvalidDataException($"Two runs of the unmutated builds differ on {scenario}: {again[0].RequestId} {again[0].What}");
            Console.WriteLine($"baseline {scenario}: {reference[scenario].Length} steps, a second run matches");
        }

        List<MutantTruthV2> results = [];
        foreach (var m in mutants)
        {
            var (mutantModern, mutantMigrator) = BuildsFor(root, m.File, m.Build);
            List<TruthRun> runs = [];
            foreach (var scenario in Scenarios)
            {
                var seen = await GroundTruth.ReplayAsync(lab, mutantModern, Shadow.Runner.Scenarios.PathOf(root, scenario), mutantMigrator);
                var differences = GroundTruth.Compare(reference[scenario], seen);
                runs.Add(new TruthRun(scenario, differences.Select(d => d.RequestId).Distinct().ToArray(),
                    differences.Take(3).Select(d => $"{d.RequestId}: {d.What}").ToArray()));
            }
            results.Add(new MutantTruthV2(m.Id, m.File, m.Operator, m.Line, m.Before, m.After, runs.ToArray()));
            Console.WriteLine($"{m.Id}: " + string.Join(", ", runs.Select(r => $"{r.Scenario} differs at {r.DifferingSteps.Length}")));
        }
        await Save(root, "results", output, new
        {
            method = "Each scenario replayed against the unmutated twin builds and each mutant, comparing every reply " +
                     "(receiptId and processedAtUtc masked) and every step's database change (primary keys dropped, foreign keys " +
                     "translated to the referenced row's business key). A scenario with a history seeds legacy's tickets and runs " +
                     "the migrator first, and modern's database after it is step 0. Two runs of the unmutated builds matched.",
            mutants = results,
        });
        return 0;
    }

    public static IReadOnlyList<(string, string, string, int, string, string, string)> Kept(string root) =>
        Load<List<TriedV2>>(root, "mutants", "candidates.json").Where(t => t.Build != null)
            .Select(t => (t.Status, t.File, t.Operator, t.Line, t.Before, t.After, t.Build!)).ToList();

    // ---- scoring ----

    /// <summary>
    /// Runs the frozen Shadow on every scenario: first clean from the source tree and from the twin
    /// builds, to count false alarms, then every mutant, scored against the recorded ground truth.
    /// </summary>
    public static async Task<int> ScoreAsync(string root, string truthFile, string output, bool withClean)
    {
        var truth = Load<JsonElement>(root, "results", truthFile).GetProperty("mutants")
            .Deserialize<List<MutantTruthV2>>(Json)!;
        var builds = Load<List<TriedV2>>(root, "mutants", "candidates.json").Where(t => t.Build != null)
            .ToDictionary(t => t.Status, t => t.Build!);
        if (File.Exists(Path.Combine(root, "eval", "v2", "blind-spot.json")))
            foreach (var p in Load<List<PortedMutant>>(root, "", "blind-spot.json")) builds[p.Id] = "v2-" + p.Id.ToLowerInvariant();
        var reports = Directory.CreateDirectory(Path.Combine(root, "eval", "reports")).FullName;
        var compact = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        await using var lab = await Lab.OpenAsync();

        List<CleanRun> clean = [];
        if (withClean)
            foreach (var scenario in Scenarios)
                foreach (var (name, modern, migrator) in new[]
                         {
                             ("source tree", (string?)null, (string?)null),
                             ("unmutated twin builds", Builds.Folder(root, BaselineModern), Builds.Folder(root, BaselineMigrator)),
                         })
                {
                    var report = await Experiment.RunAsync(lab, scenario, "clean", candidate: modern, migrator: migrator);
                    clean.Add(new CleanRun(scenario, name, report.Verdict, report.Error));
                    Console.WriteLine($"clean {scenario} from the {name}: {report.Verdict}");
                }

        List<MutantScoreV2> scores = [];
        foreach (var m in truth)
        {
            var (modern, migrator) = BuildsFor(root, m.File, builds[m.Id]);
            List<ShadowRunV2> runs = [];
            foreach (var scenario in Scenarios)
            {
                var report = await Experiment.RunAsync(lab, scenario, "clean", candidate: modern, migrator: migrator);
                await File.WriteAllTextAsync(Path.Combine(reports, $"v2-{m.Id}-{scenario}.json"), JsonSerializer.Serialize(report, compact));
                var differing = m.Scenarios.Single(t => t.Scenario == scenario).DifferingSteps.ToHashSet();
                var blocked = report.Steps.Where(s => s.Check.Verdict == "Blocked").ToArray();
                var elsewhere = blocked.Where(s => !differing.Contains(s.Request.RequestId))
                    .SelectMany(s => s.Check.LegacyViolations.Concat(s.Check.ModernViolations)).ToArray();
                runs.Add(new ShadowRunV2(
                    new ShadowRun(scenario, report.Verdict, blocked.Select(s => s.Request.RequestId).ToArray(),
                        report.Summary.Groups.Select(g => g.Id).ToArray(), report.Stopped, report.Error),
                    report.Steps.Select(s => s.Request.RequestId).FirstOrDefault(differing.Contains),
                    blocked.FirstOrDefault()?.Request.RequestId,
                    elsewhere.Count(v => v.Persistence == Violation.New), elsewhere.Count(v => v.Persistence == Violation.Persisting)));
            }
            var outcome = Scoring.Classify(m.Id, m.Scenarios, runs.Select(r => r.Run).ToList());
            scores.Add(new MutantScoreV2(m.Id, m.File, m.Operator, m.Line, m.After, outcome, runs.ToArray()));
            Console.WriteLine($"{m.Id}: {outcome.Result} {outcome.DetectedAt} {outcome.Note}");
        }

        var results = scores.Select(s => s.Outcome).ToList();
        int detected = results.Count(o => o.Result == Scoring.Detected), missed = results.Count(o => o.Result == Scoring.Missed);
        var counts = new Dictionary<string, object>
        {
            [Scoring.Detected] = detected,
            [Scoring.Missed] = missed,
            [Scoring.Inconclusive] = results.Count(o => o.Result == Scoring.Inconclusive),
            [Scoring.Equivalent] = results.Count(o => o.Result == Scoring.Equivalent),
            ["falseAlarmsOnClean"] = clean.Count(c => c.Verdict != "Passed"),
            ["lowerBound95"] = Math.Round(Scoring.LowerBound(detected, detected + missed), 4),
        };
        if (withClean)
            counts["invalid"] = Load<List<TriedV2>>(root, "mutants", "candidates.json").Count(t => t.Status == "invalid");
        Console.WriteLine(string.Join(", ", counts.Select(kv => $"{kv.Key} {kv.Value}")));
        await Save(root, "results", output, new { counts, clean, mutants = scores });
        return 0;
    }

    // ---- the V1 blind spot ----

    /// <summary>
    /// Builds the ported V1 equivalent mutants listed in eval/v2/blind-spot.json. Each replaces exact
    /// lines of the V2 source, which must occur exactly once.
    /// </summary>
    public static async Task<int> BuildPortedAsync(string root)
    {
        await using var lab = await Lab.OpenAsync();
        foreach (var p in Load<List<PortedMutant>>(root, "", "blind-spot.json"))
        {
            var lines = MutationV2.Lines(root, p.File).ToList();
            var at = Enumerable.Range(0, lines.Count - p.Before.Length + 1)
                .Where(i => lines.Skip(i).Take(p.Before.Length).SequenceEqual(p.Before)).ToArray();
            if (at.Length != 1) throw new InvalidDataException($"{p.Id}: its lines occur {at.Length} times in {p.File}.");
            lines.RemoveRange(at[0], p.Before.Length);
            lines.InsertRange(at[0], p.After);
            if (await BuildAndStartAsync(root, lab, "v2-" + p.Id.ToLowerInvariant(), p.File, Mutation.Join(lines)) is { } problem)
                throw new InvalidOperationException($"{p.Id} {problem}");
            Console.WriteLine($"{p.Id} (V1 {p.V1}) built and started");
        }
        return 0;
    }

    public static IReadOnlyList<(string, string, string, int, string, string, string)> Ported(string root) =>
        Load<List<PortedMutant>>(root, "", "blind-spot.json")
            .Select(p => (p.Id, p.File, "PORTED " + p.V1, 0, string.Join("\n", p.Before.Select(l => l.Trim())),
                string.Join("\n", p.After.Select(l => l.Trim())), "v2-" + p.Id.ToLowerInvariant())).ToList();
}
