using Shadow.Core;

namespace Shadow.Runner;

// Console view of a report. Issue groups are the headline. Each step shows only what is new
// there; the JSON keeps every violation.
public static class Printer
{
    public static void Print(Report report)
    {
        Console.WriteLine($"{report.Scenario} / {report.Variant}   {report.Verdict}");
        foreach (var step in report.Steps) PrintStep(step);
        if (report.Stopped != null) Console.WriteLine(report.Stopped);
        if (report.Error != null) Console.Error.WriteLine(report.Error);
        PrintSummary(report.Summary);
    }

    private static void PrintStep(Step step)
    {
        var check = step.Check;
        var fault = step.Request.Fault is null ? "" : $" ({step.Request.Fault})";
        Console.WriteLine($"{step.Request.RequestId}  {check.Kind}{fault}  {check.Classification}  " +
            $"receipts equal: {check.ReceiptsMatch?.ToString() ?? "unknown"}, state equal: {check.StateMatches}, " +
            $"ledger cents: {step.Legacy.State.TotalCents} vs {step.Modern.State.TotalCents}");
        if (check.Kind == RequestKind.Migration)
            Console.WriteLine($"  Migrator exited with {step.Modern.Status}: {step.Modern.Body} " +
                $"Modern lists {step.Modern.State.Exceptions.Length} exception(s).");
        if (step.Legacy.TransportError != null) Console.WriteLine("  Legacy: no response. " + step.Legacy.TransportError);
        if (step.Modern.TransportError != null) Console.WriteLine("  Modern: no response. " + step.Modern.TransportError);

        var violations = check.LegacyViolations.Concat(check.ModernViolations).ToArray();
        var fresh = violations.Where(v => v.Persistence == Violation.New).ToArray();
        // The cents of the orders that this step's new violations touch.
        var touched = fresh.SelectMany(v => v.Orders).ToHashSet();
        foreach (var row in check.ByOrder.Where(x => touched.Contains(x.OrderId))) Console.WriteLine("  " + Row(row));
        foreach (var v in fresh) Console.WriteLine($"  {v.Side} New {v.Rule}: {v.Message}");
        if (violations.Length > fresh.Length) Console.WriteLine($"  ({violations.Length - fresh.Length} persisting)");
        foreach (var row in check.LegacyMissingRows) Console.WriteLine("  Legacy, not proven: " + row);
        foreach (var row in check.ModernMissingRows) Console.WriteLine("  Modern, not proven: " + row);
    }

    private static void PrintSummary(Summary summary)
    {
        Console.WriteLine($"Issue groups: {summary.Groups.Length} ({summary.Issues.Length} issues by key)");
        foreach (var g in summary.Groups)
        {
            Console.WriteLine($"  {g.Side} {g.Rule}/{g.Field}: {g.IssueCount} issue(s) from {g.FirstStep}, keys {Few(g.Keys)}");
            Console.WriteLine($"    e.g. {g.Example}");
        }

        var cents = summary.CentsByOrder;
        // After a cutover legacy is expected to hold some history rows differently from modern.
        var off = cents.Where(x => x.Legacy != (x.LegacyExpected ?? x.Expected) || x.Modern != x.Expected).ToArray();
        Console.WriteLine($"Cents: expected {cents.Sum(x => x.Expected)} | legacy {cents.Sum(x => x.Legacy)} | " +
            $"modern {cents.Sum(x => x.Modern)}; {off.Length} order(s) off");
        foreach (var row in off.Take(5)) Console.WriteLine("  " + Row(row));
        if (off.Length > 5) Console.WriteLine($"  +{off.Length - 5} more");
        if (summary.LegacyDefectsFixed.Length != 0)
            Console.WriteLine("Legacy defects fixed in modern (not blocking): " + string.Join(", ", summary.LegacyDefectsFixed));
    }

    private static string Row(Allocation row) =>
        $"{row.OrderId} expected {row.Expected}" + (row.LegacyExpected is { } legacy ? $" (legacy {legacy})" : "") +
        $" | legacy {row.Legacy} | modern {row.Modern}";

    private static string Few(string[] keys) =>
        keys.Length <= 5 ? string.Join(", ", keys) : string.Join(", ", keys.Take(5)) + $" +{keys.Length - 5} more";
}
