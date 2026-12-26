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
    Printer.Print(report);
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
