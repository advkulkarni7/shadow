using System.Text.RegularExpressions;

namespace Shadow.Runner;

// Scenarios are chosen by name from scenarios/. A name is lowercase letters, digits and
// hyphens, so it can never be a path or reach outside that folder.
public static class Scenarios
{
    public static bool IsValidName(string name) => Regex.IsMatch(name, @"\A[a-z0-9][a-z0-9-]{0,63}\z");

    public static string PathOf(string root, string name)
    {
        if (!IsValidName(name))
            throw new ArgumentException($"Invalid scenario name '{name}'. Use lowercase letters, digits and hyphens.");
        var file = Path.Combine(root, "scenarios", name + ".json");
        return File.Exists(file) ? file : throw new FileNotFoundException($"No scenario named '{name}' in scenarios/.");
    }
}
