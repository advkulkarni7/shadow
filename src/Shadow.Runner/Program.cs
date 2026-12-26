using System.Globalization;
using System.Text.Json;
using Shadow.Runner;

return args.FirstOrDefault() switch
{
    "generate" => Generate(args[1..]),
    "record" => await RecordAsync(args[1..]),
    _ => await RunAsync(args)
};

// Replays one scenario against legacy and one modern variant, and saves the report in results/.
// "--candidate FOLDER" runs the modern app from that build folder instead of this tree's build,
// and "--migrator FOLDER" does the same for the migration.
static async Task<int> RunAsync(string[] args)
{
    string? Option(string name)
    {
        var at = Array.IndexOf(args, name);
        if (at < 0 || at + 1 >= args.Length) return null;
        var folder = Path.GetFullPath(args[at + 1]);
        args = [.. args[..at], .. args[(at + 2)..]];
        return folder;
    }
    var candidate = Option("--candidate");
    var migrator = Option("--migrator");
    // A flag given twice, or without a folder, is still there.
    if (args.Contains("--candidate") || args.Contains("--migrator")) return Usage();
    var variant = args.FirstOrDefault() ?? "clean";
    var scenario = args.ElementAtOrDefault(1) ?? variant switch
    {
        "rounding" or "no-gold" => "gold",
        "zero-subtotal" => "rejects",
        "garbled-name" => "names",
        "split-save" => "failures",
        "truncate-cents" or "silent-drop" or "no-backfill" => "cutover",
        _ => "checkout"
    };
    if (args.Length > 2 || !Experiment.Variants.Contains(variant) || !Scenarios.IsValidName(scenario)) return Usage();
    try
    {
        // Fail on a missing scenario or candidate before starting SQL Server.
        Scenarios.PathOf(Lab.FindRoot(), scenario);
        if (candidate != null) Lab.CheckCandidate(candidate);
        if (migrator != null) Lab.CheckMigrator(migrator);
    }
    catch (FileNotFoundException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 64;
    }
    try
    {
        await using var lab = await Lab.OpenAsync();
        var report = await Experiment.RunAsync(lab, scenario, variant, candidate: candidate, migrator: migrator);
        Printer.Print(report);
        var directory = Directory.CreateDirectory(Path.Combine(lab.Root, "results"));
        var file = Path.Combine(directory.FullName, $"{scenario}-{variant}-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(report, Experiment.Json));
        Console.WriteLine("Evidence: " + file);
        return ExitCode(report.Verdict);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("Inconclusive. Check Docker or SHADOW_SQL. " + ex.Message);
        return 3;
    }
}

// generate --seed 42 --orders 100 --history 30 --out scenarios/sample-100.json
static int Generate(string[] args)
{
    if (args.Length != 8 || args[0] != "--seed" || args[2] != "--orders" || args[4] != "--history" || args[6] != "--out" ||
        !ulong.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var seed) ||
        !int.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out var orders) ||
        !int.TryParse(args[5], NumberStyles.None, CultureInfo.InvariantCulture, out var history) ||
        orders is < Generator.MinOrders or > Generator.MaxOrders || history is < Generator.MinHistory or > Generator.MaxHistory)
        return Usage();
    File.WriteAllText(args[7], Generator.Generate(seed, orders, history)); // UTF-8 without a byte order mark.
    Console.WriteLine("Wrote " + args[7]);
    return 0;
}

// record: reruns every demo and rewrites examples/ and examples/index.json.
static async Task<int> RecordAsync(string[] args)
{
    if (args.Length != 0) return Usage();
    try
    {
        var folder = Directory.CreateDirectory(Path.Combine(Lab.FindRoot(), "examples")).FullName;
        await using var lab = await Lab.OpenAsync();
        await Recorder.RecordAsync(lab, folder, Console.Out);
        Console.WriteLine("Wrote examples/index.json");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("Recording failed. " + ex.Message);
        return 3;
    }
}

static int ExitCode(string verdict) => verdict switch { "Passed" => 0, "Blocked" => 2, _ => 3 };

static int Usage()
{
    Console.Error.WriteLine($"""
        Usage:
          dotnet run --project src/Shadow.Runner -- [VARIANT] [SCENARIO] [--candidate FOLDER] [--migrator FOLDER]
            VARIANT is one of: {string.Join(", ", Experiment.Variants)}
            SCENARIO is the name of a file in scenarios/ without .json, such as checkout, gold, rejects, names, failures, cutover or sample-100
            --candidate runs another build of Northstar.Modern as the modern side,
            --migrator another build of Northstar.Migrator as the migration
          dotnet run --project src/Shadow.Runner -- generate --seed N --orders {Generator.MinOrders}-{Generator.MaxOrders} --history {Generator.MinHistory}-{Generator.MaxHistory} --out FILE
          dotnet run --project src/Shadow.Runner -- record
        """);
    return 64;
}
