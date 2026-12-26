using System.Data;
using Microsoft.Data.SqlClient;
using Shadow.Core;

namespace Shadow.Runner.Adapters;

// One writer, one committed request at a time, fresh private databases, no background writes.
// Change Tracking gives changed primary keys, not a historical record of every statement.
public sealed class TrackingReader(string connection, IProjection adapter)
{
    private Projection? prior;
    private long version;

    public async Task<State> StartAsync()
    {
        if (prior != null) throw new InvalidOperationException("Already initialized.");
        foreach (var table in adapter.Tables)
            await Lab.ExecuteAsync(connection, $"ALTER TABLE dbo.[{table.Name}] ENABLE CHANGE_TRACKING");

        await using var db = new SqlConnection(connection);
        await db.OpenAsync();
        using var tx = db.BeginTransaction(IsolationLevel.Snapshot);
        await CheckCoverage(db, tx);
        version = await CurrentVersion(db, tx);
        prior = await adapter.ReadAsync(db, tx);
        await tx.CommitAsync();
        return prior.State;
    }

    public async Task<Observation> AfterAsync(Reply reply)
    {
        if (prior == null) throw new InvalidOperationException("No evidence baseline.");
        await using var db = new SqlConnection(connection);
        await db.OpenAsync();
        using var tx = db.BeginTransaction(IsolationLevel.Snapshot);
        await CheckCoverage(db, tx);
        var end = await CurrentVersion(db, tx);
        if (end < version) throw new InvalidDataException("Database version moved backwards.");
        var current = await adapter.ReadAsync(db, tx);
        List<ChangedKey> changes = [];
        foreach (var table in adapter.Tables)
        {
            // Table names and columns come from the two hard-coded adapters, never HTTP.
            await using var query = new SqlCommand($"""
                IF COALESCE(CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID(N'dbo.{table.Name}')), @last + 1) > @last
                    THROW 51001, 'Missing or expired Change Tracking window.', 1;
                SELECT CONVERT(varchar(64), ct.[{table.PrimaryKey}]), ct.SYS_CHANGE_OPERATION,
                       ct.SYS_CHANGE_VERSION
                FROM CHANGETABLE(CHANGES dbo.[{table.Name}], @last) AS ct
                ORDER BY ct.SYS_CHANGE_VERSION, ct.[{table.PrimaryKey}];
                """, db, tx);
            query.Parameters.Add("@last", SqlDbType.BigInt).Value = version;
            await using var rows = await query.ExecuteReaderAsync();
            while (await rows.ReadAsync())
            {
                var key = rows.GetString(0);
                var operation = rows.GetString(1);
                var changed = rows.GetInt64(2);
                var oldOwner = prior.Owners.GetValueOrDefault((table.Name, key));
                var owner = current.Owners.GetValueOrDefault((table.Name, key));
                if (changed <= version || changed > end || (owner == null && oldOwner == null))
                    throw new InvalidDataException($"Cannot resolve evidence for {table.Name}/{key}.");
                changes.Add(new ChangedKey(table.Name, key, operation, changed, oldOwner, owner));
            }
        }
        if (changes.Count == 0 && !prior.State.Equivalent(current.State))
            throw new InvalidDataException("State changed without a corresponding tracked key.");
        await tx.CommitAsync();
        var result = new Observation(reply.Status, reply.Body, reply.Receipt, reply.TransportError,
            current.State, version, end, changes.ToArray());
        version = end;
        prior = current;
        return result;
    }

    private async Task CheckCoverage(SqlConnection db, SqlTransaction tx)
    {
        await using var cmd = new SqlCommand("""
            SELECT SCHEMA_NAME(t.schema_id) + '.' + t.name, c.object_id
            FROM sys.tables t LEFT JOIN sys.change_tracking_tables c ON t.object_id = c.object_id
            WHERE t.is_ms_shipped = 0
            """, db, tx);
        await using var rows = await cmd.ExecuteReaderAsync();
        var required = adapter.Tables.Select(t => "dbo." + t.Name).ToHashSet();
        while (await rows.ReadAsync())
        {
            var name = rows.GetString(0);
            if (!required.Remove(name) || rows.IsDBNull(1))
                throw new InvalidDataException("Unmapped or untracked table: " + name);
        }
        if (required.Count != 0) throw new InvalidDataException("A tracked table is missing.");
    }

    private static async Task<long> CurrentVersion(SqlConnection db, SqlTransaction tx)
    {
        await using var cmd = new SqlCommand("SELECT CHANGE_TRACKING_CURRENT_VERSION()", db, tx);
        return await cmd.ExecuteScalarAsync() is long v ? v :
            throw new InvalidDataException("Database Change Tracking is unavailable.");
    }
}
