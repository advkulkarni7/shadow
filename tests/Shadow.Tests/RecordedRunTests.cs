using System.Text.Json;
using Shadow.Runner;

namespace Shadow.Tests;

// The recorded runs in examples/ are what the viewer shows, so they must match their index.
public sealed class RecordedRunTests
{
    private static readonly string Examples = Path.Combine(Lab.FindRoot(), "examples");

    [Fact]
    public void The_index_lists_every_demo_and_each_file_matches_its_entry()
    {
        var index = JsonSerializer.Deserialize<Recorder.Entry[]>(
            File.ReadAllText(Path.Combine(Examples, "index.json")), Experiment.Json)!;
        Assert.Equal(Recorder.Demos, index.Select(e => (e.Scenario, e.Variant)));

        foreach (var entry in index)
        {
            var path = Path.Combine(Examples, entry.File);
            Assert.Equal($"{entry.Scenario}-{entry.Variant}.json", entry.File);
            Assert.InRange(new FileInfo(path).Length, 1, Recorder.MaxBytes);

            using var report = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = report.RootElement;
            Assert.Equal(entry.Scenario, root.GetProperty("scenario").GetString());
            Assert.Equal(entry.Variant, root.GetProperty("variant").GetString());
            Assert.Equal(entry.Verdict, root.GetProperty("verdict").GetString());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("error").ValueKind);
            Assert.Equal(JsonValueKind.Null, root.GetProperty("stopped").ValueKind);
            Assert.Equal(entry.Variant == "clean" ? "Passed" : "Blocked", entry.Verdict);
        }
    }
}
