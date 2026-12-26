using System.Data;
using Microsoft.Data.SqlClient;
using Shadow.Core;

namespace Shadow.Runner.Adapters;

// Writes a scenario's history straight into legacy's Tickets table, before go-live, the way
// legacy's checkout never would: dollars to four decimal places, and dirty rows too. Legacy's
// checkout is not involved.
public static class LegacyHistory
{
    public static async Task SeedAsync(string connection, IEnumerable<HistoryRow> history)
    {
        await using var db = new SqlConnection(connection);
        await db.OpenAsync();
        await using var transaction = (SqlTransaction)await db.BeginTransactionAsync();
        foreach (var row in history)
        {
            await using var insert = new SqlCommand("""
                INSERT INTO dbo.Tickets (TicketNo, Buyer, BuyerName, Remittance, IsGold, Gross, Discount, Paid)
                VALUES (@ticket, @buyer, @name, @remittance, @gold, @gross, @discount, @paid)
                """, db, transaction);
            insert.Parameters.Add("@ticket", SqlDbType.NVarChar, 48).Value = row.OrderId;
            insert.Parameters.Add("@buyer", SqlDbType.NVarChar, 48).Value = row.CustomerId;
            insert.Parameters.Add("@name", SqlDbType.NVarChar, 100).Value = row.CustomerName;
            insert.Parameters.Add("@remittance", SqlDbType.NVarChar, 48).Value = row.PaymentId;
            insert.Parameters.Add("@gold", SqlDbType.Bit).Value = row.Tier == "Gold";
            foreach (var (name, dollars) in new[] { ("@gross", row.Subtotal), ("@discount", row.Discount), ("@paid", row.Paid) })
                insert.Parameters.Add(new SqlParameter(name, SqlDbType.Decimal) { Precision = 19, Scale = 4, Value = dollars });
            await insert.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }
}
