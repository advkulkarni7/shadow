using System.Text.Json;
using Shadow.Core;

namespace Shadow.Runner;

// Re-records the demo runs into examples/ and writes examples/index.json for the viewer.
public static class Recorder
{
    // Quick demos on the small hand-written scenarios, then every V1 variant on sample-100. The
    // V2 variants join once the generator writes the requests that trigger them; until then
    // they would pass on sample-100, which is not what a recorded defect run should show.
    public static readonly string[] SampleVariants = ["clean", "mispost", "duplicate", "rounding", "no-gold", "missing-field"];

    public static readonly (string Scenario, string Variant)[] Demos =
    [
        ("checkout", "clean"), ("checkout", "mispost"), ("checkout", "duplicate"), ("checkout", "missing-field"),
        ("gold", "clean"), ("gold", "rounding"), ("gold", "no-gold"),
        .. SampleVariants.Select(variant => ("sample-100", variant))
    ];

    // Reports are written without indentation: on sample-100 an indented report reaches about
    // 8.5 MB, and the plan keeps each one under about 10 MB.
    private static readonly JsonSerializerOptions Compact = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };

    public const long MaxBytes = 10L * 1024 * 1024;

    public sealed record Entry(string Scenario, string Variant, string Verdict, string File);

    public static async Task<Entry[]> RecordAsync(Lab lab, string folder, TextWriter log)
    {
        List<Entry> index = [];
        foreach (var (scenario, variant) in Demos)
        {
            var report = await Experiment.RunAsync(lab, scenario, variant);
            if (report.Error != null) throw new InvalidDataException($"{scenario} / {variant} failed: {report.Error}");
            var file = $"{scenario}-{variant}.json";
            var path = Path.Combine(folder, file);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, Compact));
            var bytes = new FileInfo(path).Length;
            if (bytes > MaxBytes) throw new InvalidDataException($"{file} is {bytes} bytes, over the {MaxBytes}-byte limit.");
            index.Add(new Entry(scenario, variant, report.Verdict, file));
            log.WriteLine($"{file,-34} {report.Verdict,-12} {bytes / 1048576.0,6:F2} MB");
        }
        await File.WriteAllTextAsync(Path.Combine(folder, "index.json"), JsonSerializer.Serialize(index, Indented) + "\n");
        return index.ToArray();
    }
}
