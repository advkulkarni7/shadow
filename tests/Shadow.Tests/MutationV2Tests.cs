using System.Text.Json;
using Shadow.Eval;
using Shadow.Runner;

namespace Shadow.Tests;

// The second evaluation's mutation plan, on the live modern checkout and migrator, and its scoring helpers.
public sealed class MutationV2Tests
{
    private static readonly string Root = Lab.FindRoot();
    private static readonly MutationPlanV2 Plan = MutationPlanV2.Read(Root);

    private static (FileScope File, string[] Lines, string[] Scope) Scoped(string project)
    {
        var file = Plan.Files.Single(f => MutationV2.ProjectOf(f.File) == project);
        var lines = MutationV2.Lines(Root, file.File);
        return (file, lines, Mutation.ScopeLines(lines, Plan.For(file)).Select(i => lines[i]).ToArray());
    }

    [Fact]
    public void The_plan_fixes_a_new_seed_and_15_mutants_over_modern_and_the_migrator()
    {
        Assert.Equal((20261227UL, 15), (Plan.Seed, Plan.Keep));
        Assert.NotEqual(MutationPlan.Read(Root).Seed, Plan.Seed);
        Assert.Equal(new[] { "Northstar.Modern", "Northstar.Migrator" }, Plan.Files.Select(f => MutationV2.ProjectOf(f.File)));
        Assert.Equal(MutationPlan.Read(Root).ExcludeLinesContaining, Plan.ExcludeLinesContaining);
    }

    [Fact]
    public void Modern_s_scope_is_its_handler_and_helpers_including_validation_conflicts_names_and_idempotency()
    {
        var (_, _, scope) = Scoped("Northstar.Modern");
        Assert.DoesNotContain(scope, l => l.Contains("variant"));
        Assert.DoesNotContain(scope, l => l.Contains("EnsureCreatedAsync") || l.Contains("READY"));
        Assert.DoesNotContain(scope, l => l.TrimStart().StartsWith("//"));
        Assert.Contains(scope, l => l.Contains("k.Kind == IdempotencyKey.Payment && k.BusinessKey == x.PaymentId"));
        Assert.Contains(scope, l => l.Contains("order.AccountName != x.CustomerName"));
        Assert.Contains(scope, l => l.Contains("CustomerName is { Length: >= 1 and <= 100 }"));
        Assert.Contains(scope, l => l.Contains("public bool Valid()"));
    }

    [Fact]
    public void The_migrator_s_scope_is_its_migration_and_ticket_checks_without_startup_or_variant_guards()
    {
        var (_, lines, scope) = Scoped("Northstar.Migrator");
        Assert.DoesNotContain(scope, l => l.Contains("variant"));
        Assert.DoesNotContain(scope, l => l.Contains("GetEnvironmentVariable"));
        Assert.Contains(scope, l => l.Contains(": decimal.Round(discount, MidpointRounding.AwayFromZero));"));
        Assert.Contains(scope, l => l.Contains("INSERT INTO dbo.IdempotencyKeys"));
        Assert.Contains(scope, l => l.Contains("if (Paid != Gross - Discount)"));
        Assert.Contains(scope, l => l.Contains("Regex.IsMatch(value"));
        Assert.Contains(scope, l => l.Contains("await command.ExecuteNonQueryAsync();"));
        Assert.Contains("return 0;", lines.Select(l => l.Trim()));
    }

    [Fact]
    public void Every_candidate_changes_only_lines_in_its_own_file_s_scope_and_the_seed_fixes_the_order()
    {
        var ordered = MutationV2.InSeedOrder(Root, Plan);
        static object Key(FileCandidate c) => (c.File, c.Candidate.Operator, c.Candidate.Line, c.Candidate.Before, c.Candidate.After);
        Assert.Equal(ordered.Select(Key), MutationV2.InSeedOrder(Root, Plan).Select(Key));
        Assert.Contains(ordered, c => c.File.Contains("Migrator"));
        foreach (var file in Plan.Files)
        {
            var lines = MutationV2.Lines(Root, file.File);
            var scope = Mutation.ScopeLines(lines, Plan.For(file));
            Assert.All(ordered.Where(c => c.File == file.File), c =>
                Assert.All(Enumerable.Range(c.Candidate.Line - 1, c.Candidate.OldLines.Length), i => Assert.Contains(i, scope)));
        }
    }

    [Fact]
    public void The_committed_candidates_and_patches_come_from_the_source_in_seed_order()
    {
        var tried = JsonSerializer.Deserialize<List<TriedV2>>(
            File.ReadAllText(Path.Combine(Root, "eval", "v2", "mutants", "candidates.json")), Evaluation.Json)!;
        var ordered = MutationV2.InSeedOrder(Root, Plan);
        Assert.Equal(tried.Select(t => (t.Order, t.File, t.Operator, t.Line, t.Before, t.After)),
            ordered.Select((c, i) => (i + 1, c.File, c.Candidate.Operator, c.Candidate.Line, c.Candidate.Before, c.Candidate.After)));
        var kept = tried.Where(t => t.Build != null).ToArray();
        Assert.Equal(Plan.Keep, kept.Length);
        foreach (var t in kept)
        {
            var c = ordered[t.Order - 1];
            Assert.Equal(File.ReadAllText(Path.Combine(Root, "eval", "v2", "mutants", t.Status + ".patch")),
                Mutation.Patch(c.File, MutationV2.Lines(Root, c.File), c.Candidate));
        }
    }

    [Fact]
    public void Each_ported_v1_mutant_changes_lines_that_occur_exactly_once_in_the_v2_source()
    {
        var ported = JsonSerializer.Deserialize<List<PortedMutant>>(
            File.ReadAllText(Path.Combine(Root, "eval", "v2", "blind-spot.json")), Evaluation.Json)!;
        Assert.Equal(new[] { "M01", "M02", "M03", "M06" }, ported.Select(p => p.V1));
        foreach (var p in ported)
        {
            var lines = MutationV2.Lines(Root, p.File).ToList();
            var at = Enumerable.Range(0, lines.Count - p.Before.Length + 1)
                .Count(i => lines.Skip(i).Take(p.Before.Length).SequenceEqual(p.Before));
            Assert.Equal(1, at);
            Assert.NotEqual(p.Before, p.After);
        }
    }

    [Fact]
    public void The_lower_bound_is_the_one_sided_95_percent_clopper_pearson_bound()
    {
        Assert.Equal(Math.Pow(0.05, 1.0 / 8), Scoring.LowerBound(8, 8), 4);   // V1: 8 of 8, about 69%
        Assert.Equal(0.5293, Scoring.LowerBound(7, 8), 3);
        Assert.Equal(0, Scoring.LowerBound(0, 5));
        Assert.True(Scoring.LowerBound(15, 15) > Scoring.LowerBound(8, 8));
    }
}
