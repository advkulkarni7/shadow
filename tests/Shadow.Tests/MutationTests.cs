using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shadow.Eval;
using Shadow.Runner;

namespace Shadow.Tests;

// The V1 evaluation's mutation script, on the V1 plan and on Northstar.Modern's Program.cs as
// it was at the eval-v1 tag. eval/v1/Program.cs is a frozen copy of that file, so the live
// source can change for V2 while these checks, and the committed V1 patches, stay valid.
public sealed class MutationTests
{
    private static readonly string Root = Lab.FindRoot();
    private static readonly MutationPlan Plan = MutationPlan.Read(Root);
    private static readonly string FrozenSource = Path.Combine(Root, "eval", "v1", "Program.cs");
    private static readonly string[] Lines = Mutation.ReadLines(File.ReadAllText(FrozenSource));

    [Fact]
    public void The_frozen_copy_is_the_source_at_eval_v1()
    {
        // The SHA-256 of `git show eval-v1:src/Northstar.Modern/Program.cs`. CI checks out without
        // tags, so the hash is pinned here instead of reading the tag.
        Assert.Equal("7d960d98e668427e37b18b216538e13da8a4614d7be56583be912cb67b76e9ec",
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(FrozenSource))));
    }

    [Fact]
    public void The_committed_candidates_and_patches_come_from_the_frozen_source_in_seed_order()
    {
        var tried = JsonSerializer.Deserialize<List<Tried>>(
            File.ReadAllText(Path.Combine(Root, "eval", "mutants", "candidates.json")), Evaluation.Json)!;
        var ordered = Mutation.InSeedOrder(Mutation.Enumerate(Lines, Plan), Plan.Seed);
        Assert.Equal(tried.Select(t => (t.Order, t.Operator, t.Line, t.Before, t.After)),
            ordered.Select((c, i) => (i + 1, c.Operator, c.Line, c.Before, c.After)));

        var kept = tried.Where(t => t.Build != null).ToArray();
        Assert.Equal(Plan.Keep, kept.Length);
        foreach (var t in kept)
            Assert.Equal(File.ReadAllText(Path.Combine(Root, "eval", "mutants", t.Status + ".patch")),
                Mutation.Patch(Plan.File, Lines, ordered[t.Order - 1]));
    }

    private static int LineOf(string text) => Array.FindIndex(Lines, l => l.Contains(text, StringComparison.Ordinal)) + 1;

    [Fact]
    public void The_scope_is_the_handler_and_its_helpers_without_variant_guards_or_startup()
    {
        var scope = Mutation.ScopeLines(Lines, Plan).Select(i => Lines[i]).ToArray();
        Assert.DoesNotContain(scope, l => l.Contains("variant"));
        Assert.DoesNotContain(scope, l => l.Contains("var earlier") || l.Contains("owner = earlier")); // the mispost block
        Assert.DoesNotContain(scope, l => l.Contains("EnsureCreatedAsync") || l.Contains("StartAsync") || l.Contains("READY"));
        Assert.DoesNotContain(scope, l => l.TrimStart().StartsWith("//"));
        Assert.Contains(scope, l => l.Contains("Math.Round(x.SubtotalCents / 10m, rounding)"));
        Assert.Contains(scope, l => l.Contains("[\"totalCents\"] = p.GrossCents - p.SavingCents"));
        Assert.Contains(scope, l => l.Contains("public bool Valid()"));
    }

    [Fact]
    public void Every_candidate_changes_only_lines_in_scope()
    {
        var scope = Mutation.ScopeLines(Lines, Plan);
        Assert.All(Mutation.Enumerate(Lines, Plan), c =>
            Assert.All(Enumerable.Range(c.Line - 1, c.OldLines.Length), i => Assert.Contains(i, scope)));
    }

    [Theory]
    [InlineData("COMPARE", "if (prior.Count > 1)", "if (prior.Count <= 1)")]
    [InlineData("COMPARE", "if (order is not null)", "if (order is null)")]
    [InlineData("ARITH", "AmountCents = order.GrossCents - order.SavingCents", "AmountCents = order.GrossCents + order.SavingCents")]
    [InlineData("CONST", "x.SubtotalCents / 10m", "x.SubtotalCents / 11m")]
    [InlineData("ROUND", "(long)Math.Round(x.SubtotalCents / 10m, rounding)", "(long)Math.Floor(x.SubtotalCents / 10m)")]
    [InlineData("CONDITION", "ch == '-' || char.IsAsciiDigit(ch)", "s.All(ch => char.IsAsciiDigit(ch) ||")]
    [InlineData("RETURN", "if (!x.Valid()) return Results.BadRequest();", "if (!x.Valid()) { }")]
    [InlineData("SWAP", "[\"orderId\"] = p.Code, [\"customerId\"] = p.Account", "[\"orderId\"] = p.Account, [\"customerId\"] = p.Code")]
    public void Each_operator_makes_the_expected_text_change(string op, string site, string after)
    {
        var line = LineOf(site);
        Assert.Contains(Mutation.Enumerate(Lines, Plan), c => c.Operator == op && c.Line == line && c.After.Contains(after));
    }

    [Fact]
    public void A_condition_over_two_lines_is_replaced_as_a_whole()
    {
        var c = Assert.Single(Mutation.Enumerate(Lines, Plan), c => c.OldLines.Length == 2);
        Assert.Equal(("CONDITION", LineOf("if (order.Code != x.OrderId")), (c.Operator, c.Line));
        Assert.Equal(new[] { "        if (true)" }, c.NewLines);
    }

    [Fact]
    public void The_seed_fixes_the_order()
    {
        var all = Mutation.Enumerate(Lines, Plan);
        var order = Mutation.InSeedOrder(all, Plan.Seed);
        Assert.Equal(order, Mutation.InSeedOrder(all, Plan.Seed));
        Assert.NotEqual(order, Mutation.InSeedOrder(all, Plan.Seed + 1));
        Assert.Equal(all.ToHashSet(), order.ToHashSet()); // The same candidates, reordered.
    }

    [Fact]
    public void Each_patch_turns_the_original_into_the_mutant()
    {
        foreach (var c in Mutation.Enumerate(Lines, Plan))
            Assert.Equal(Mutation.Apply(Lines, c), ApplyPatch(Lines, Mutation.Patch(Plan.File, Lines, c)));
    }

    // A small applier for one-hunk unified diffs: it checks every context and removed line.
    private static string ApplyPatch(string[] original, string patch)
    {
        var lines = patch.TrimEnd('\n').Split('\n');
        Assert.Equal($"--- a/{Plan.File}", lines[0]);
        var header = Regex.Match(lines[2], @"^@@ -(\d+),(\d+) \+(\d+),(\d+) @@$");
        Assert.True(header.Success);
        var start = int.Parse(header.Groups[1].Value) - 1;
        var result = original.Take(start).ToList();
        var at = start;
        foreach (var line in lines.Skip(3))
        {
            if (line[0] is ' ' or '-') Assert.Equal(original[at++], line[1..]);
            if (line[0] is ' ' or '+') result.Add(line[1..]);
        }
        Assert.Equal(int.Parse(header.Groups[2].Value), at - start);
        Assert.Equal(int.Parse(header.Groups[4].Value), result.Count - start);
        result.AddRange(original.Skip(at));
        return Mutation.Join(result);
    }
}
