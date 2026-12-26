using Shadow.Core;
using Shadow.Runner;

namespace Shadow.Tests;

// Phase 5: the modern side can run from another build folder, such as a mutant.
public sealed partial class SqlTests
{
    private static string ModernBuild()
    {
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        return Path.Combine(Lab.FindRoot(), "src", "Northstar.Modern", "bin", configuration, "net10.0");
    }

    [Fact]
    public async Task A_copied_build_of_modern_runs_as_the_candidate()
    {
        // Copy the build somewhere else, so the run cannot fall back to the source tree's own build.
        var copy = Path.Combine(AppContext.BaseDirectory, "candidate-copy");
        if (Directory.Exists(copy)) Directory.Delete(copy, recursive: true);
        foreach (var file in Directory.EnumerateFiles(ModernBuild(), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(ModernBuild(), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var clean = await Experiment.RunAsync(fixture.Value, "checkout", "clean", candidate: copy);
        Assert.Equal(("Passed", 3, (string?)null), (clean.Verdict, clean.Steps.Length, clean.Error));
        // The variant still reaches the candidate.
        var mispost = await Experiment.RunAsync(fixture.Value, "checkout", "mispost", candidate: copy);
        Assert.Equal(StepClass.MigrationRegression, mispost.Steps[1].Check.Classification);
    }

    [Fact]
    public void A_candidate_folder_must_hold_the_modern_app()
    {
        Lab.CheckCandidate(ModernBuild());
        Assert.Throws<FileNotFoundException>(() => Lab.CheckCandidate(AppContext.BaseDirectory));
        Lab.CheckMigrator(MigratorBuild());
        Assert.Throws<FileNotFoundException>(() => Lab.CheckMigrator(ModernBuild()));
    }

    private static string MigratorBuild() => ModernBuild().Replace("Northstar.Modern", "Northstar.Migrator");

    [Fact]
    public async Task A_copied_build_of_the_migrator_runs_as_the_migration()
    {
        var copy = Path.Combine(AppContext.BaseDirectory, "migrator-copy");
        if (Directory.Exists(copy)) Directory.Delete(copy, recursive: true);
        foreach (var file in Directory.EnumerateFiles(MigratorBuild(), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(MigratorBuild(), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var clean = await Experiment.RunAsync(fixture.Value, "cutover", "clean", migrator: copy);
        Assert.Equal(("Passed", (string?)null), (clean.Verdict, clean.Error));
        // The variant still reaches the migrator from the copy.
        var dropped = await Experiment.RunAsync(fixture.Value, "cutover", "silent-drop", migrator: copy);
        Assert.Equal(StepClass.MigrationRegression, dropped.Steps[0].Check.Classification);
    }
}
