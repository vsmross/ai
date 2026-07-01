using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using SafeSqlMcp.Models;

namespace SafeSqlMcp.Policy;

/// <summary>
/// Asks SQL Server itself "how expensive would this be" via SET SHOWPLAN_XML,
/// without actually running the query. This is meaningfully different from
/// guessing based on query shape - it uses the real query optimizer and the
/// real table statistics, so it catches the case that actually matters: a
/// syntactically fine SELECT that happens to be a full scan over 40 million rows
/// because the WHERE clause doesn't hit an index.
/// </summary>
public class QueryCostEstimator(string connectionString)
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    public async Task<double> EstimateCostAsync(string sql, CancellationToken ct = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);

        // SHOWPLAN_XML must be the only statement in the batch and the connection
        // must not execute anything else while it's on - we open a dedicated
        // connection per estimate call to keep this isolated.
        await using (var on = new SqlCommand("SET SHOWPLAN_XML ON", connection))
            await on.ExecuteNonQueryAsync(ct);

        string? planXml = null;
        try
        {
            await using var planCmd = new SqlCommand(sql, connection);
            await using var reader = await planCmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
                planXml = reader.GetString(0);
        }
        finally
        {
            await using var off = new SqlCommand("SET SHOWPLAN_XML OFF", connection);
            await off.ExecuteNonQueryAsync(ct);
        }

        if (planXml is null) return double.MaxValue; // couldn't get a plan - fail safe (reject)

        return ParseEstimatedCost(planXml);
    }

    private static double ParseEstimatedCost(string planXml)
    {
        var doc = XDocument.Parse(planXml);

        // The top-level StmtSimple node carries StatementSubTreeCost - the optimizer's
        // total estimated cost for the whole statement, in the same "query bucks"
        // unit SSMS shows you as a percentage of batch cost.
        var stmt = doc.Descendants(Ns + "StmtSimple").FirstOrDefault();
        var costAttr = stmt?.Attribute("StatementSubTreeCost");

        if (costAttr is null || !double.TryParse(costAttr.Value, out var cost))
            return double.MaxValue; // couldn't parse - fail safe

        return cost;
    }
}
