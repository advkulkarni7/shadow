using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shadow.Eval;

public sealed record ScopeRegion(string Name, string Start, string End);

/// <summary>The fixed plan in eval/mutation-plan.json, committed before any mutant was built.</summary>
public sealed record MutationPlan(ulong Seed, int Keep, string File, ScopeRegion[] Scope, string[] ExcludeLinesContaining)
{
    public static MutationPlan Read(string root) =>
        JsonSerializer.Deserialize<MutationPlan>(System.IO.File.ReadAllText(Path.Combine(root, "eval", "mutation-plan.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
}

/// <summary>One mutation: replace OldLines, which start at Line (1-based), with NewLines.</summary>
public sealed record Candidate(string Operator, int Line, string[] OldLines, string[] NewLines)
{
    public string Before => string.Join("\n", OldLines.Select(l => l.Trim()));
    public string After => string.Join("\n", NewLines.Select(l => l.Trim()));
}

/// <summary>
/// The mutation script. Plain text replacement with no parser: each operator finds its sites
/// with a regular expression or by counting brackets on the lines in scope. A mutant that does
/// not compile is rejected by the build later and listed as invalid.
/// </summary>
public static class Mutation
{
    /// <summary>The operators, in the order they are tried on each line.</summary>
    public static readonly (string Name, string Change)[] Operators =
    [
        ("COMPARE", "Flip a comparison: == and !=, < and >=, <= and >, is null and is not null."),
        ("ARITH", "Swap an arithmetic operator: + and -, * and /."),
        ("CONST", "Change a numeric literal by +1 or -1."),
        ("ROUND", "Change the rounding: Math.Round(x, mode) becomes Math.Floor(x), Math.Ceiling(x) or Math.Truncate(x)."),
        ("CONDITION", "Remove a condition: an if always runs, or one operand of && or || is dropped."),
        ("RETURN", "Remove an early return inside an if."),
        ("SWAP", "Swap two values: adjacent initializer values on one line, or the operands of - and /."),
    ];

    public static string[] ReadLines(string text) =>
        text.Replace("\r", "").TrimEnd('\n').Split('\n');

    public static string Join(IEnumerable<string> lines) => string.Join("\n", lines) + "\n";

    /// <summary>
    /// The 0-based lines that may be mutated: each scope region from its start marker to the first
    /// later line equal to its end marker, without blank lines, comments and lines that contain an
    /// excluded word. An excluded if that opens a block takes the block with it, because that code
    /// only runs for a defect variant. Any other excluded line, such as a method signature with a
    /// variant parameter, is excluded alone.
    /// </summary>
    public static SortedSet<int> ScopeLines(IReadOnlyList<string> lines, MutationPlan plan)
    {
        var scope = new SortedSet<int>();
        foreach (var region in plan.Scope)
        {
            var start = Find(lines, 0, l => l.Contains(region.Start, StringComparison.Ordinal), region.Name);
            var end = Find(lines, start + 1, l => l.Trim() == region.End, region.Name);
            for (var i = start; i <= end; i++) scope.Add(i);
        }
        for (var i = 0; i < lines.Count; i++)
        {
            if (!scope.Contains(i)) continue;
            var text = lines[i].Trim();
            if (text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal)) scope.Remove(i);
            else if (plan.ExcludeLinesContaining.Any(word => text.Contains(word, StringComparison.Ordinal)))
            {
                scope.Remove(i);
                if (text.StartsWith("if (", StringComparison.Ordinal) && i + 1 < lines.Count && lines[i + 1].Trim() == "{")
                {
                    for (int j = i + 1, depth = 0; j < lines.Count; j++)
                    {
                        depth += lines[j].Count(c => c == '{') - lines[j].Count(c => c == '}');
                        scope.Remove(j);
                        if (depth == 0) break;
                    }
                }
            }
        }
        return scope;
    }

    /// <summary>Every candidate, line by line and operator by operator. Identical results are kept once.</summary>
    public static List<Candidate> Enumerate(IReadOnlyList<string> lines, MutationPlan plan)
    {
        List<Candidate> found = [];
        foreach (var i in ScopeLines(lines, plan))
        {
            var line = lines[i];
            found.AddRange(Compare(line).Select(changed => One("COMPARE", i, line, changed)));
            found.AddRange(Arith(line).Select(changed => One("ARITH", i, line, changed)));
            found.AddRange(Constants(line).Select(changed => One("CONST", i, line, changed)));
            found.AddRange(Rounding(line).Select(changed => One("ROUND", i, line, changed)));
            found.AddRange(Conditions(lines, i));
            found.AddRange(Returns(lines, i));
            found.AddRange(Swaps(line).Select(changed => One("SWAP", i, line, changed)));
        }
        return found.DistinctBy(c => (c.Line, c.OldLines.Length, string.Join("\n", c.NewLines))).ToList();
    }

    /// <summary>The candidates in the seed's order: a Fisher-Yates shuffle driven by SplitMix64.</summary>
    public static List<Candidate> InSeedOrder(IReadOnlyList<Candidate> candidates, ulong seed)
    {
        var order = candidates.ToList();
        var random = new SplitMix64(seed);
        for (var i = order.Count - 1; i > 0; i--)
        {
            var j = random.Below(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }
        return order;
    }

    public static string Apply(IReadOnlyList<string> lines, Candidate c)
    {
        var changed = lines.ToList();
        changed.RemoveRange(c.Line - 1, c.OldLines.Length);
        changed.InsertRange(c.Line - 1, c.NewLines);
        return Join(changed);
    }

    /// <summary>A unified diff of one candidate, with three lines of context, that git apply accepts.</summary>
    public static string Patch(string path, IReadOnlyList<string> lines, Candidate c)
    {
        var first = c.Line - 1;
        var start = Math.Max(0, first - 3);
        var afterOld = first + c.OldLines.Length;
        var stop = Math.Min(lines.Count, afterOld + 3);
        var context = stop - afterOld + first - start;
        var text = new StringBuilder()
            .Append($"--- a/{path}\n+++ b/{path}\n")
            .Append(CultureInfo.InvariantCulture,
                $"@@ -{start + 1},{context + c.OldLines.Length} +{start + 1},{context + c.NewLines.Length} @@\n");
        for (var i = start; i < first; i++) text.Append(' ').Append(lines[i]).Append('\n');
        foreach (var old in c.OldLines) text.Append('-').Append(old).Append('\n');
        foreach (var line in c.NewLines) text.Append('+').Append(line).Append('\n');
        for (var i = afterOld; i < stop; i++) text.Append(' ').Append(lines[i]).Append('\n');
        return text.ToString();
    }

    private static readonly Dictionary<string, string> Flips = new()
    {
        ["=="] = "!=", ["!="] = "==", ["<"] = ">=", ["<="] = ">", [">"] = "<=", [">="] = "<",
    };

    private static readonly Dictionary<string, string> ArithmeticSwaps = new()
    {
        ["+"] = "-", ["-"] = "+", ["*"] = "/", ["/"] = "*",
    };

    // Operators stand between spaces, which keeps => and generic brackets such as Task<IResult> out.
    private static IEnumerable<string> Compare(string line)
    {
        foreach (Match m in Regex.Matches(line, @"(?<= )(==|!=|<=|>=|<|>)(?= )"))
            yield return Replace(line, m.Index, m.Length, Flips[m.Value]);
        foreach (Match m in Regex.Matches(line, @"\bis not null\b"))
            yield return Replace(line, m.Index, m.Length, "is null");
        foreach (Match m in Regex.Matches(line, @"\bis null\b"))
            yield return Replace(line, m.Index, m.Length, "is not null");
    }

    private static IEnumerable<string> Arith(string line)
    {
        foreach (Match m in Regex.Matches(line, @"(?<= )[-+*/](?= )"))
            yield return Replace(line, m.Index, 1, ArithmeticSwaps[m.Value]);
    }

    private static IEnumerable<string> Constants(string line)
    {
        foreach (Match m in Regex.Matches(line, @"(?<![\w.])(\d[\d_]*)([Lm]?)(?![\w.])"))
        {
            var value = long.Parse(m.Groups[1].Value.Replace("_", ""), CultureInfo.InvariantCulture);
            foreach (var changed in new[] { value + 1, value - 1 })
                yield return Replace(line, m.Index, m.Length, changed.ToString(CultureInfo.InvariantCulture) + m.Groups[2].Value);
        }
    }

    private static IEnumerable<string> Rounding(string line)
    {
        foreach (Match m in Regex.Matches(line, @"Math\.Round\(([^(),]+), [^()]+\)"))
            foreach (var function in new[] { "Floor", "Ceiling", "Truncate" })
                yield return Replace(line, m.Index, m.Length, $"Math.{function}({m.Groups[1].Value})");
    }

    private static IEnumerable<Candidate> Conditions(IReadOnlyList<string> lines, int i)
    {
        var line = lines[i];
        var at = line.IndexOf("if (", StringComparison.Ordinal);
        if (at >= 0 && line[..at].Trim().Length == 0)
        {
            var (endLine, endColumn) = Closing(lines, i, at + 3);
            var text = line[..(at + 3)] + "(true)" + lines[endLine][(endColumn + 1)..];
            yield return new Candidate("CONDITION", i + 1, lines.Skip(i).Take(endLine - i + 1).ToArray(), [text]);
        }
        foreach (Match m in Regex.Matches(line, @"(?<= )(\|\||&&)(?= |$)"))
        {
            var left = OperandStart(line, m.Index);
            var right = OperandEnd(line, m.Index + 2);
            if (left >= 0)
                yield return One("CONDITION", i, line, (line[..left] + line[(m.Index + 2)..].TrimStart()).TrimEnd());
            if (right >= 0)
            {
                var head = line[..m.Index];
                if (head.Trim().Length > 0) head = head.TrimEnd();
                yield return One("CONDITION", i, line, head + line[right..]);
            }
        }
    }

    private static IEnumerable<Candidate> Returns(IReadOnlyList<string> lines, int i)
    {
        var line = lines[i];
        var trimmed = line.TrimStart();
        var at = line.IndexOf(" return ", StringComparison.Ordinal);
        if (trimmed.StartsWith("if (", StringComparison.Ordinal) && at >= 0)
            yield return One("RETURN", i, line, line[..at] + " { }");
        else if (trimmed.StartsWith("return ", StringComparison.Ordinal) && i > 0 && lines[i - 1].TrimEnd().EndsWith(')'))
            yield return One("RETURN", i, line, line[..(line.Length - trimmed.Length)] + "{ }");
    }

    private static IEnumerable<string> Swaps(string line)
    {
        var indent = line[..(line.Length - line.TrimStart().Length)];
        var body = line.Trim();
        var comma = body.EndsWith(',') ? "," : "";
        if (comma.Length > 0) body = body[..^1];
        var items = SplitTopLevel(body).Select(s => s.Trim()).ToArray();
        if (items.Length >= 2 && items.All(s => s.Contains(" = ", StringComparison.Ordinal) && !s.StartsWith("var ", StringComparison.Ordinal)))
        {
            for (var k = 0; k + 1 < items.Length; k++)
            {
                var a = items[k].Split(" = ", 2);
                var b = items[k + 1].Split(" = ", 2);
                var swapped = items.ToArray();
                swapped[k] = $"{a[0]} = {b[1]}";
                swapped[k + 1] = $"{b[0]} = {a[1]}";
                yield return indent + string.Join(", ", swapped) + comma;
            }
        }
        foreach (Match m in Regex.Matches(line, @"(?<![\w.])([\w.]+) ([-/]) ([\w.]+)(?![\w.(])"))
            yield return Replace(line, m.Index, m.Length, $"{m.Groups[3].Value} {m.Groups[2].Value} {m.Groups[1].Value}");
    }

    private static Candidate One(string op, int i, string oldLine, string newLine) => new(op, i + 1, [oldLine], [newLine]);

    private static string Replace(string line, int index, int length, string with) =>
        line[..index] + with + line[(index + length)..];

    private static int Find(IReadOnlyList<string> lines, int from, Func<string, bool> match, string region)
    {
        for (var i = from; i < lines.Count; i++) if (match(lines[i])) return i;
        throw new InvalidDataException($"Scope region '{region}' not found.");
    }

    /// <summary>The line and column of the bracket that closes the one at (line, column).</summary>
    private static (int Line, int Column) Closing(IReadOnlyList<string> lines, int line, int column)
    {
        var depth = 0;
        for (var i = line; i < lines.Count; i++)
            for (var j = i == line ? column : 0; j < lines[i].Length; j++)
            {
                if (lines[i][j] == '(') depth++;
                else if (lines[i][j] == ')' && --depth == 0) return (i, j);
            }
        throw new InvalidDataException($"Unbalanced brackets from line {line + 1}.");
    }

    /// <summary>Where the operand that ends before `end` starts on this line, or -1 when it is empty.</summary>
    private static int OperandStart(string line, int end)
    {
        int depth = 0, start = 0;
        for (var i = end - 1; i >= 0; i--)
        {
            var c = line[i];
            if (c is ')' or ']' or '}') depth++;
            else if (c is '(' or '[' or '{')
            {
                if (depth == 0) { start = i + 1; break; }
                depth--;
            }
            else if (depth == 0 && i > 0 && line.Substring(i - 1, 2) is "&&" or "||" or "=>") { start = i + 1; break; }
        }
        while (start < end && line[start] == ' ') start++;
        return start < end ? start : -1;
    }

    /// <summary>Just after the operand that starts at `from` on this line, or -1 when it is empty.</summary>
    private static int OperandEnd(string line, int from)
    {
        int depth = 0, i = from;
        for (; i < line.Length; i++)
        {
            var c = line[i];
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}')
            {
                if (depth == 0) break;
                depth--;
            }
            else if (depth == 0 && (c is ';' or ',' or '?' || (i + 1 < line.Length && line.Substring(i, 2) is "&&" or "||"))) break;
        }
        var end = i;
        while (end > from && line[end - 1] == ' ') end--;
        return line[from..end].Trim().Length > 0 ? end : -1;
    }

    /// <summary>Splits on commas that are not inside brackets.</summary>
    private static List<string> SplitTopLevel(string text)
    {
        List<string> parts = [];
        int depth = 0, start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '(' or '[' or '{') depth++;
            else if (text[i] is ')' or ']' or '}') depth--;
            else if (text[i] == ',' && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }
        parts.Add(text[start..]);
        return parts;
    }
}

/// <summary>SplitMix64, written out so a seed gives the same order on every .NET version.</summary>
public sealed class SplitMix64(ulong seed)
{
    private ulong state = seed;

    public ulong Next()
    {
        state += 0x9E3779B97F4A7C15;
        var z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    public int Below(int n) => (int)(Next() % (ulong)n);
}
