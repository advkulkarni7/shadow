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

    // A scenario file is either a list of requests, or an object with the legacy `history` written
    // before go-live and the `requests` replayed after it. A field left out of a request stays
    // null: the contract treats it as missing, and Shadow sends the request without it. Each
    // request needs its own requestId, because that names its step.
    public static Scenario Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var scenario = document.RootElement.ValueKind == JsonValueKind.Array
            ? new Scenario([], JsonSerializer.Deserialize<Checkout[]>(json, Experiment.Json)!)
            : JsonSerializer.Deserialize<Scenario>(json, Experiment.Json)!;
        var history = scenario.History ?? [];
        var requests = scenario.Requests ?? [];
        if (requests.Length == 0 && history.Length == 0) throw new InvalidDataException("Empty scenario.");

        if (requests.Any(r => string.IsNullOrEmpty(r.RequestId) || r.RequestId == Checkout.Migration.RequestId) ||
            requests.Select(r => r.RequestId).Distinct(StringComparer.Ordinal).Count() != requests.Length)
            throw new InvalidDataException(
                $"Every request in a scenario needs its own requestId, and {Checkout.Migration.RequestId} names step 0.");
        if (requests.FirstOrDefault(r => r.Fault is not null && !Fault.All.Contains(r.Fault)) is { } unknown)
            throw new InvalidDataException($"Unknown fault '{unknown.Fault}' on {unknown.RequestId}.");
        CheckHistory(history, requests);
        return new Scenario(history, requests);
    }

    // History rows must fit legacy's Tickets table, and requests may only reuse the IDs of clean
    // history rows in whole cents: the contract does not say what a retry of any other row returns.
    private static void CheckHistory(HistoryRow[] history, Checkout[] requests)
    {
        foreach (var row in history)
        {
            if (row.OrderId is not { Length: >= 1 and <= 48 } || row.PaymentId is not { Length: >= 1 and <= 48 } ||
                row.CustomerId is not { Length: <= 48 } || row.CustomerName is not { Length: <= 100 } ||
                row.Tier is not ("Standard" or "Gold"))
                throw new InvalidDataException($"History row {row.OrderId} does not fit legacy's Tickets table.");
            if (new[] { row.Subtotal, row.Discount, row.Paid }.Any(d => decimal.Round(d, 4) != d || Math.Abs(d) >= 1_000_000_000_000_000m))
                throw new InvalidDataException($"History row {row.OrderId} has an amount legacy cannot hold to four decimal places.");
        }
        if (history.Select(r => r.OrderId).Distinct(StringComparer.Ordinal).Count() != history.Length ||
            history.Select(r => r.PaymentId).Distinct(StringComparer.Ordinal).Count() != history.Length)
            throw new InvalidDataException("History rows need their own order and payment IDs.");

        var reusable = history.Where(r => Migration.Problem(r) is null && Migration.AsLegacy(r).Capture.Cents % 1 == 0 &&
            Migration.AsLegacy(r).Order.DiscountCents % 1 == 0).ToArray();
        foreach (var row in history.Except(reusable))
            if (requests.FirstOrDefault(r => r.OrderId == row.OrderId || r.PaymentId == row.PaymentId) is { } reuse)
                throw new InvalidDataException(
                    $"{reuse.RequestId} reuses the IDs of history row {row.OrderId}, which is dirty or not in whole cents.");
    }
}

// What a scenario file holds. History is empty for a scenario without a migration.
public sealed record Scenario(HistoryRow[] History, Checkout[] Requests);
