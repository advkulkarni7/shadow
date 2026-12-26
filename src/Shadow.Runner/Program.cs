using System.Text.Json;
using Shadow.Runner;

var variant = args.FirstOrDefault() ?? "clean";
var scenario = args.ElementAtOrDefault(1) ?? (variant is "rounding" or "no-gold" ? "gold" : "checkout");
if (args.Length > 2 || !Experiment.Variants.Contains(variant) || scenario is not ("checkout" or "gold"))
{
    Console.Error.WriteLine("Usage: dotnet run --project src/Shadow.Runner -- [clean|mispost|duplicate|rounding|no-gold|missing-field] [checkout|gold]");
    return 64;
}
try
{
    await using var lab = await Lab.OpenAsync();
    var report = await Experiment.RunAsync(lab, scenario, variant);
    Console.WriteLine($"{scenario} / {variant}   {report.Verdict}");
    foreach (var step in report.Steps)
    {
        Console.WriteLine($"{step.Request.RequestId}  {step.Check.Classification}  " +
            $"receipts equal: {step.Check.ReceiptsMatch?.ToString() ?? "unknown"}, " +
            $"state equal: {step.Check.StateMatches}, ledger cents: {step.Legacy.State.TotalCents} vs {step.Modern.State.TotalCents}");
        if (step.Legacy.TransportError != null) Console.WriteLine("  Legacy: no response. " + step.Legacy.TransportError);
        if (step.Modern.TransportError != null) Console.WriteLine("  Modern: no response. " + step.Modern.TransportError);
        foreach (var row in step.Check.ByOrder.Where(x => x.Legacy != x.Expected || x.Modern != x.Expected))
            Console.WriteLine($"  {row.OrderId} expected {row.Expected} | legacy {row.Legacy} | modern {row.Modern}");
        foreach (var v in step.Check.LegacyViolations.Concat(step.Check.ModernViolations))
            Console.WriteLine($"  {v.Side} {v.Persistence} {v.Rule}: {v.Message}");
        foreach (var row in step.Check.LegacyMissingRows) Console.WriteLine("  Legacy, not proven: " + row);
        foreach (var row in step.Check.ModernMissingRows) Console.WriteLine("  Modern, not proven: " + row);
    }
    if (report.Stopped != null) Console.WriteLine(report.Stopped);
    if (report.Error != null) Console.Error.WriteLine(report.Error);

    var summary = report.Summary;
    Console.WriteLine($"Unique issues: {summary.Issues.Length}");
    foreach (var issue in summary.Issues)
        Console.WriteLine($"  {issue.Side} {issue.Rule} {issue.Key}/{issue.Field}  " +
            $"{issue.FirstStep} to {issue.LastStep}, {issue.StepCount} step(s): {issue.Message}");
    if (summary.LegacyDefectsFixed.Length != 0)
        Console.WriteLine("Legacy defects fixed in modern (not blocking): " + string.Join(", ", summary.LegacyDefectsFixed));
    var directory = Directory.CreateDirectory(Path.Combine(lab.Root, "results"));
    var file = Path.Combine(directory.FullName, $"{scenario}-{variant}-{Guid.NewGuid():N}.json");
    await File.WriteAllTextAsync(file, JsonSerializer.Serialize(report, Experiment.Json));
    Console.WriteLine("Evidence: " + file);
    return report.Verdict switch { "Passed" => 0, "Blocked" => 2, _ => 3 };
}
catch (Exception ex)
{
    Console.Error.WriteLine("Inconclusive. Check Docker or SHADOW_SQL. " + ex.Message);
    return 3;
}
