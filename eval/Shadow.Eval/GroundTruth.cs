using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Shadow.Core;
using Shadow.Runner;
using Shadow.Runner.Adapters;

namespace Shadow.Eval;

/// <summary>
/// What one request did: its reply with the generated values masked, and the rows it added to
/// or removed from the database, written without physical keys.
/// </summary>
public sealed record Observed(string RequestId, string Reply, string[] Added, string[] Removed);

/// <summary>Where a mutant's behaviour differs from the unmutated build at one request.</summary>
public sealed record Difference(string RequestId, string What);

/// <summary>
/// The independent ground truth for the evaluation. It replays a scenario against one build of the
/// modern app and records what each request did. Lab only starts the app and its database; the
/// requests, the table dumps and the comparison are all done here. Shadow's adapters and rules are
/// never used: the dump knows nothing about Northstar beyond what SQL Server's catalog says.
/// </summary>
public static class GroundTruth
{
    /// <summary>Receipt values each build generates. Their presence is compared, their values are not.</summary>
    public static readonly string[] GeneratedFields = ["receiptId", "processedAtUtc"];

    /// <summary>
    /// Replays a scenario against one build of the modern app and, when it has a history, one build
    /// of the migrator. The history goes straight into a legacy database, as Shadow puts it there,
    /// the migrator runs once, and modern's database after it is step 0. A request that carries a
    /// payment fault gets the same temporary trigger Shadow uses. Nothing else of Shadow is used.
    /// </summary>
    public static async Task<Observed[]> ReplayAsync(Lab lab, string build, string scenarioFile, string? migrator = null)
    {
        var text = await File.ReadAllTextAsync(scenarioFile);
        var parsed = Scenarios.Read(text);
        using var scenario = JsonDocument.Parse(text);
        var requests = scenario.RootElement.ValueKind == JsonValueKind.Array
            ? scenario.RootElement.EnumerateArray().ToArray()
            : scenario.RootElement.GetProperty("requests").EnumerateArray().ToArray();
        await using var app = await lab.CreateAsync(true, "clean", candidate: build);
        List<Observed> seen = [];
        var before = await DumpAsync(app.Connection);
        if (parsed.History.Length > 0)
        {
            // Legacy's own app creates its tables; the history goes straight into them.
            await using var legacy = await lab.CreateAsync(false);
            await LegacyHistory.SeedAsync(legacy.Connection, parsed.History);
            var migrated = await lab.MigrateAsync(legacy.Connection, app.Connection, "clean", migrator);
            var after = await DumpAsync(app.Connection);
            var (added, removed) = Delta(before, after);
            seen.Add(new Observed(Checkout.Migration.RequestId,
                migrated.TransportError is null ? $"exit {migrated.Status}" : "no exit: " + migrated.TransportError, added, removed));
            before = after;
        }
        for (var i = 0; i < requests.Length; i++)
        {
            // The fault is an instruction to the harness, never part of the request.
            var request = JsonNode.Parse(requests[i].GetRawText())!.AsObject();
            request.Remove("fault");
            string reply;
            await using (await Faults.InstallAsync(parsed.Requests[i], (app.Connection, new PaymentTable("Captures", "PaymentId"))))
                reply = await SendAsync(app.Http, request.ToJsonString());
            var after = await DumpAsync(app.Connection);
            var (added, removed) = Delta(before, after);
            seen.Add(new Observed(parsed.Requests[i].RequestId, reply, added, removed));
            before = after;
        }
        return seen.ToArray();
    }

    /// <summary>Every difference between the unmutated build's run and a mutant's run of the same scenario.</summary>
    public static List<Difference> Compare(IReadOnlyList<Observed> baseline, IReadOnlyList<Observed> mutant)
    {
        List<Difference> found = [];
        for (var i = 0; i < baseline.Count; i++)
        {
            var (b, m) = (baseline[i], mutant[i]);
            if (b.Reply != m.Reply)
                found.Add(new Difference(b.RequestId, $"reply was {m.Reply}, not {b.Reply}"));
            if (!b.Added.SequenceEqual(m.Added) || !b.Removed.SequenceEqual(m.Removed))
                found.Add(new Difference(b.RequestId,
                    $"database change was +[{string.Join("; ", m.Added)}] -[{string.Join("; ", m.Removed)}], " +
                    $"not +[{string.Join("; ", b.Added)}] -[{string.Join("; ", b.Removed)}]"));
        }
        return found;
    }

    /// <summary>The status and body, with generated values masked and object keys in a fixed order.</summary>
    public static string NormalizeReply(int status, string body)
    {
        try
        {
            var node = JsonNode.Parse(body);
            if (node is JsonObject receipt)
                foreach (var field in GeneratedFields)
                    if (receipt.ContainsKey(field)) receipt[field] = "(generated)";
            return $"{status} {Canonical(node)}";
        }
        catch (JsonException)
        {
            return $"{status} {body}"; // Empty or not JSON: compare the raw text.
        }
    }

    /// <summary>Rows added and removed between two dumps, counting duplicates.</summary>
    public static (string[] Added, string[] Removed) Delta(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var left = before.GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count());
        List<string> added = [];
        foreach (var row in after)
        {
            if (left.TryGetValue(row, out var n) && n > 0) left[row] = n - 1;
            else added.Add(row);
        }
        var removed = left.SelectMany(kv => Enumerable.Repeat(kv.Key, kv.Value));
        return (added.Order(StringComparer.Ordinal).ToArray(), removed.Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// A row as text without physical keys: primary key columns are dropped, and each foreign key
    /// becomes the business key of the row it points to. `businessKeyOf` answers for one target.
    /// </summary>
    public static string RowText(string table, IReadOnlyDictionary<string, string> row, ISet<string> primaryKey,
        IReadOnlyDictionary<string, (string Table, string Column)> foreignKeys, Func<string, string, string, string> businessKeyOf)
    {
        var parts = row.Where(column => !primaryKey.Contains(column.Key))
            .Select(column => foreignKeys.TryGetValue(column.Key, out var target)
                ? $"{column.Key}->{businessKeyOf(target.Table, target.Column, column.Value)}"
                : $"{column.Key}={column.Value}")
            .Order(StringComparer.Ordinal);
        return $"{table}({string.Join(", ", parts)})";
    }

    private static async Task<string> SendAsync(HttpClient http, string json)
    {
        try
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await http.PostAsync("/checkout", content);
            return NormalizeReply((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return "no reply: " + ex.GetType().Name;
        }
    }

    /// <summary>
    /// Every row of every user table, sorted. The catalog says which columns are primary keys,
    /// which are foreign keys, and what a referenced table's business key is: its first unique
    /// index, by name, that is not the primary key.
    /// </summary>
    private static async Task<List<string>> DumpAsync(string connection)
    {
        await using var db = new SqlConnection(connection);
        await db.OpenAsync();
        var tables = (await QueryAsync(db, "SELECT name FROM sys.tables WHERE is_ms_shipped = 0")).Select(r => r[0]).ToList();
        var primary = (await QueryAsync(db, """
            SELECT t.name, c.name FROM sys.indexes i
            JOIN sys.tables t ON t.object_id = i.object_id
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.is_primary_key = 1 AND t.is_ms_shipped = 0
            """)).ToLookup(r => r[0], r => r[1]);
        var foreign = (await QueryAsync(db, """
            SELECT pt.name, pc.name, rt.name, rc.name FROM sys.foreign_key_columns f
            JOIN sys.tables pt ON pt.object_id = f.parent_object_id
            JOIN sys.columns pc ON pc.object_id = f.parent_object_id AND pc.column_id = f.parent_column_id
            JOIN sys.tables rt ON rt.object_id = f.referenced_object_id
            JOIN sys.columns rc ON rc.object_id = f.referenced_object_id AND rc.column_id = f.referenced_column_id
            """)).ToLookup(r => r[0], r => (Column: r[1], Target: (Table: r[2], Column: r[3])));
        var business = (await QueryAsync(db, """
            SELECT t.name, i.name, c.name FROM sys.indexes i
            JOIN sys.tables t ON t.object_id = i.object_id
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.is_unique = 1 AND i.is_primary_key = 0 AND t.is_ms_shipped = 0
            ORDER BY t.name, i.name, ic.key_ordinal
            """)).GroupBy(r => r[0]).ToDictionary(g => g.Key, g => g.Where(r => r[1] == g.First()[1]).Select(r => r[2]).ToArray());

        var rows = new Dictionary<string, List<Dictionary<string, string>>>();
        foreach (var table in tables) rows[table] = await RowsAsync(db, table);

        string BusinessKeyOf(string table, string column, string value)
        {
            if (value == "null") return "null";
            var target = rows.GetValueOrDefault(table)?.FirstOrDefault(r => r.GetValueOrDefault(column) == value);
            if (target is null) return "(missing)";
            return business.TryGetValue(table, out var key)
                ? string.Join("+", key.Select(c => $"{c}={target[c]}"))
                : "(no business key)";
        }

        List<string> dump = [];
        foreach (var table in tables)
        {
            var primaryKey = primary[table].ToHashSet();
            var foreignKeys = foreign[table].ToDictionary(f => f.Column, f => f.Target);
            dump.AddRange(rows[table].Select(row => RowText(table, row, primaryKey, foreignKeys, BusinessKeyOf)));
        }
        dump.Sort(StringComparer.Ordinal);
        return dump;
    }

    private static async Task<List<Dictionary<string, string>>> RowsAsync(SqlConnection db, string table)
    {
        await using var command = new SqlCommand($"SELECT * FROM [{table.Replace("]", "]]")}]", db);
        await using var reader = await command.ExecuteReaderAsync();
        List<Dictionary<string, string>> rows = [];
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, string>();
            for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = Text(reader.GetValue(i));
            rows.Add(row);
        }
        return rows;
    }

    private static async Task<List<string[]>> QueryAsync(SqlConnection db, string sql)
    {
        await using var command = new SqlCommand(sql, db);
        await using var reader = await command.ExecuteReaderAsync();
        List<string[]> rows = [];
        while (await reader.ReadAsync())
            rows.Add(Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetString(i)).ToArray());
        return rows;
    }

    private static string Text(object value) => value switch
    {
        DBNull => "null",
        string s => s,
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "null"
    };

    private static string Canonical(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject o => "{" + string.Join(",", o.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => JsonSerializer.Serialize(p.Key) + ":" + Canonical(p.Value))) + "}",
        JsonArray a => "[" + string.Join(",", a.Select(Canonical)) + "]",
        _ => node.ToJsonString()
    };
}
