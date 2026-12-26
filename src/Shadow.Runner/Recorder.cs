using System.Text.Json;
using Shadow.Core;

namespace Shadow.Runner;

// Re-records the demo runs into examples/ and writes examples/index.json for the viewer.
public static class Recorder
{
    // Each small hand-written scenario with clean and the variants it was written for, then clean
    // and every variant on the generated sample-100.
    public static readonly (string Scenario, string Variant)[] Demos =
    [
        ("checkout", "clean"), ("checkout", "mispost"), ("checkout", "duplicate"), ("checkout", "missing-field"),
        ("gold", "clean"), ("gold", "rounding"), ("gold", "no-gold"),
        ("rejects", "clean"), ("rejects", "zero-subtotal"),
        ("names", "clean"), ("names", "garbled-name"),
        ("failures", "clean"), ("failures", "split-save"),
        ("cutover", "clean"), ("cutover", "truncate-cents"), ("cutover", "silent-drop"), ("cutover", "no-backfill"),
        ("cutover", "garbled-name"),
        .. Experiment.Variants.Select(variant => ("sample-100", variant))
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
