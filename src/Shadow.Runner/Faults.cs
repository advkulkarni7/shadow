using Shadow.Core;
using Shadow.Runner.Adapters;

namespace Shadow.Runner;

// Shadow's own fault injection. The apps never change: a fault is set up in each side's database
// before its request and taken down after that step's evidence has been read.
public static class Faults
{
    public const string TriggerName = "ShadowPaymentWriteFails";

    // Makes inserting the request's payment fail on every side given. Returns what removes the
    // fault again, or null when the request carries none.
    public static async Task<IAsyncDisposable?> InstallAsync(Checkout request,
        params (string Connection, PaymentTable Table)[] sides)
    {
        if (request.Fault is null) return null;
        if (request.Fault != Fault.PaymentWriteFails) throw new InvalidDataException($"Unknown fault '{request.Fault}'.");
        var installed = new Installed();
        try
        {
            foreach (var (connection, table) in sides)
            {
                await Lab.ExecuteAsync(connection, CreateTrigger(table, request.PaymentId ?? ""));
                installed.Connections.Add(connection);
            }
            return installed;
        }
        catch
        {
            await installed.DisposeAsync();
            throw;
        }
    }

    // An AFTER INSERT trigger that fails the statement, and so rolls back its transaction, when a
    // row with this payment ID is inserted. The table and column come from the two hard-coded
    // adapters; the payment ID is quoted as an N'' literal with its quotes doubled.
    public static string CreateTrigger(PaymentTable table, string paymentId) => $"""
        CREATE TRIGGER dbo.[{TriggerName}] ON dbo.[{table.Name}] AFTER INSERT AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM inserted WHERE [{table.PaymentIdColumn}] = N'{paymentId.Replace("'", "''")}')
                THROW 50001, N'Shadow fault: the payment write fails.', 1;
        END
        """;

    private sealed class Installed : IAsyncDisposable
    {
        public List<string> Connections { get; } = [];

        public async ValueTask DisposeAsync()
        {
            foreach (var connection in Connections)
                await Lab.ExecuteAsync(connection, $"DROP TRIGGER IF EXISTS dbo.[{TriggerName}]");
        }
    }
}
