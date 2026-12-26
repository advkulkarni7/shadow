using System.Text.Json;
using System.Text.RegularExpressions;
using Shadow.Core;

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

    // The requests in a scenario file. A field left out of a request stays null: the contract
    // treats it as missing, and Shadow sends the request without it. Each request needs its own
    // requestId, because that names its step.
    public static Checkout[] Read(string json)
    {
        var requests = JsonSerializer.Deserialize<Checkout[]>(json, Experiment.Json);
        if (requests is not { Length: > 0 }) throw new InvalidDataException("Empty scenario.");
        if (requests.Any(r => string.IsNullOrEmpty(r.RequestId)) ||
            requests.Select(r => r.RequestId).Distinct(StringComparer.Ordinal).Count() != requests.Length)
            throw new InvalidDataException("Every request in a scenario needs its own requestId.");
        if (requests.FirstOrDefault(r => r.Fault is not null && !Fault.All.Contains(r.Fault)) is { } unknown)
            throw new InvalidDataException($"Unknown fault '{unknown.Fault}' on {unknown.RequestId}.");
        return requests;
    }
}
