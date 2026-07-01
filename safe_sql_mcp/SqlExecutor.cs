using System.Text;
using Microsoft.Data.SqlClient;

namespace SafeSqlMcp.Data;

/// <summary>
/// Thin execution layer. By design this trusts its caller completely - it does NOT
/// re-validate SQL. Every code path that reaches here must have already gone through
/// SqlPolicyEngine. Keeping execution dumb and the policy engine smart means there's
/// exactly one place to audit for "is this safe."
/// </summary>
public class SqlExecutor(string connectionString)
{
    /// <summary>Runs a validated SELECT and returns results as a compact, LLM-friendly
    /// markdown-ish table rather than raw JSON - fewer tokens, easier for Claude to read.</summary>
    public async Task<(string formatted, int rowCount)> ExecuteReadAsync(string sql, CancellationToken ct = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var columnNames = Enumerable.Range(0, reader.FieldCount)
            .Select(reader.GetName)
            .ToArray();

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(" | ", columnNames));
        sb.AppendLine(string.Join(" | ", columnNames.Select(_ => "---")));

        var rowCount = 0;
        while (await reader.ReadAsync(ct))
        {
            var values = new object?[reader.FieldCount];
            reader.GetValues(values!);
            sb.AppendLine(string.Join(" | ", values.Select(FormatCell)));
            rowCount++;
        }

        if (rowCount == 0)
            return ("(no rows returned)", 0);

        return (sb.ToString(), rowCount);
    }

    /// <summary>Used by dry-run: wraps the statement in a transaction that is always
    /// rolled back, capturing rows-affected without committing anything. This is the
    /// safest possible way to preview a write's blast radius - we let SQL Server
    /// actually evaluate the WHERE clause against real data rather than guessing.</summary>
    public async Task<int> EstimateAffectedRowsAsync(string sql, CancellationToken ct = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = connection.BeginTransaction();

        try
        {
            await using var cmd = new SqlCommand(sql, connection, transaction) { CommandTimeout = 10 };
            var affected = await cmd.ExecuteNonQueryAsync(ct);
            return affected;
        }
        finally
        {
            // Always roll back - this method previews, never commits.
            await transaction.RollbackAsync(ct);
        }
    }

    /// <summary>Executes a write for real, inside a transaction with a row-count guard:
    /// if the actual affected rows exceed the policy ceiling, roll back instead of
    /// committing. This catches the case where data changed between dry-run and
    /// execute (TOCTOU) and the write turned out bigger than what was approved.</summary>
    public async Task<int> ExecuteWriteAsync(string sql, int maxRowsAffected, CancellationToken ct = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = connection.BeginTransaction();

        try
        {
            await using var cmd = new SqlCommand(sql, connection, transaction) { CommandTimeout = 10 };
            var affected = await cmd.ExecuteNonQueryAsync(ct);

            if (affected > maxRowsAffected)
            {
                await transaction.RollbackAsync(ct);
                throw new InvalidOperationException(
                    $"Write would affect {affected} rows, exceeding the policy limit of {maxRowsAffected}. " +
                    "Rolled back. This can happen if data changed between dry-run and execution - run dry_run_write again.");
            }

            await transaction.CommitAsync(ct);
            return affected;
        }
        catch
        {
            if (transaction.Connection != null) // not already rolled back above
                await transaction.RollbackAsync(ct);
            throw;
        }
    }

    private static string FormatCell(object? value) => value switch
    {
        null or DBNull => "NULL",
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss"),
        DateTimeOffset dto => dto.ToString("yyyy-MM-dd HH:mm:ss zzz"),
        decimal d => d.ToString("0.####"),
        _ => value.ToString() ?? ""
    };
}
