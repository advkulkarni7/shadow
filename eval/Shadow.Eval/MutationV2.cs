using System.Text.Json;

namespace Shadow.Eval;

/// <summary>One file of the second evaluation's plan, and its regions in scope.</summary>
public sealed record FileScope(string File, ScopeRegion[] Scope);

/// <summary>
/// The fixed plan in eval/mutation-plan-v2.json, committed before any V2 mutant was built. It is the
/// first plan's shape over several files: the same operators and scope rules apply to each.
/// </summary>
public sealed record MutationPlanV2(ulong Seed, int Keep, FileScope[] Files, string[] ExcludeLinesContaining)
{
    public static MutationPlanV2 Read(string root) =>
        JsonSerializer.Deserialize<MutationPlanV2>(File.ReadAllText(Path.Combine(root, "eval", "mutation-plan-v2.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    /// <summary>One file's part of the plan in the first plan's shape, so its scope rules apply unchanged.</summary>
    public MutationPlan For(FileScope file) => new(Seed, Keep, file.File, file.Scope, ExcludeLinesContaining);
}

/// <summary>A candidate in one of the plan's files.</summary>
public sealed record FileCandidate(string File, Candidate Candidate);

public static class MutationV2
{
    /// <summary>The lines of one of the plan's files, as the source tree holds them.</summary>
    public static string[] Lines(string root, string file) => Mutation.ReadLines(File.ReadAllText(Path.Combine(root, file)));

    /// <summary>Every candidate in every file, in the plan's file order, then shuffled once with the seed.</summary>
    public static List<FileCandidate> InSeedOrder(string root, MutationPlanV2 plan)
    {
        List<FileCandidate> all = [];
        foreach (var file in plan.Files)
            all.AddRange(Mutation.Enumerate(Lines(root, file.File), plan.For(file)).Select(c => new FileCandidate(file.File, c)));
        return Mutation.InSeedOrder(all, plan.Seed);
    }

    /// <summary>The project a file belongs to, such as Northstar.Migrator for src/Northstar.Migrator/Program.cs.</summary>
    public static string ProjectOf(string file) => file.Split('/')[1];
}
