using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Shadow.Eval;

/// <summary>
/// Builds a copy of Northstar.Modern, or of another Northstar project, with a given Program.cs into its own folder under
/// eval/builds, which Shadow can then run as the modern side. The copy lives under eval/work,
/// inside the repository, so it builds with the same Directory.Build.props as the original.
/// </summary>
public static class Builds
{
    public static string Folder(string root, string name) => Path.Combine(root, "eval", "builds", name);

    /// <summary>Returns null when the build succeeds, or its first compiler error.</summary>
    public static Task<string?> BuildAsync(string root, string name, string program) =>
        BuildAsync(root, name, program, "Northstar.Modern");

    /// <summary>Builds a copy of one of the Northstar projects, such as Northstar.Migrator, with the given Program.cs.</summary>
    public static async Task<string?> BuildAsync(string root, string name, string program, string project)
    {
        var source = Path.Combine(root, "src", project);
        var work = Path.Combine(root, "eval", "work", name);
        var output = Folder(root, name);
        foreach (var folder in new[] { work, output })
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(work);
        // Only the source files: the project, Program.cs, Store.cs, appsettings.json and the lock file.
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(work, Path.GetFileName(file)));
        await File.WriteAllTextAsync(Path.Combine(work, "Program.cs"), program);

        var (exitCode, log) = await RunAsync("dotnet",
            ["build", Path.Combine(work, project + ".csproj"), "-c", "Release", "-o", output, "-nologo", "-v:q"]);
        if (exitCode == 0) return null;
        var error = log.Split('\n').Select(l => Regex.Match(l, @"error (CS\d+): (.*?)(\s+\[.*\])?\s*$")).FirstOrDefault(m => m.Success);
        return error is null ? $"dotnet build exited with code {exitCode}" : $"{error.Groups[1].Value}: {error.Groups[2].Value}";
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string program, string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start " + program);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await errors);
    }
}
