using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol.Server;
using SafeSqlMcp.Data;
using SafeSqlMcp.Models;
using SafeSqlMcp.Policy;
using SafeSqlMcp.Services;

namespace SafeSqlMcp.Mcp;

[McpServerToolType]
public class DatabaseTools(
    SqlPolicyEngine policyEngine,
    QueryCostEstimator costEstimator,
    SqlExecutor executor,
    DryRunTokenStore tokenStore,
    AuditLogger audit,
    SqlPolicyOptions options)
{
    [McpServerTool, Description(
        "Run a read-only SQL SELECT query against the database. The query is " +
        "validated against a table allowlist, automatically capped at a row limit " +
        "if you don't specify one, and rejected if SQL Server estimates it would be " +
        "too expensive to run. Only single SELECT statements are allowed - no " +
        "multi-statement batches, no EXEC, no system procedures.")]
    public async Task<string> QueryDatabase(
        [Description("A single T-SQL SELECT statement.")] string sql,
        [Description("Identifier for who/what is making this call, for audit purposes.")] string callerId)
    {
        var stopwatch = Stopwatch.StartNew();
        var decision = policyEngine.ValidateRead(sql);

        if (decision.Outcome == PolicyOutcome.Rejected)
        {
            await audit.LogAsync(new AuditEntry
            {
                ToolName = "query_database",
                CallerId = callerId,
                RequestedSql = sql,
                Outcome = "rejected",
                RejectionReason = decision.RejectionReason,
                DurationMs = stopwatch.ElapsedMilliseconds
            });
            return $"Query rejected by policy: {decision.RejectionReason}";
        }

        var cost = await costEstimator.EstimateCostAsync(decision.RewrittenSql!);
        if (cost > options.MaxEstimatedCost)
        {
            await audit.LogAsync(new AuditEntry
            {
                ToolName = "query_database",
                CallerId = callerId,
                RequestedSql = sql,
                RewrittenSql = decision.RewrittenSql,
                Outcome = "rejected",
                RejectionReason = $"Estimated cost {cost:F1} exceeds ceiling {options.MaxEstimatedCost:F1}",
                DurationMs = stopwatch.ElapsedMilliseconds
            });
            return $"Query rejected: estimated execution cost ({cost:F1}) exceeds the policy ceiling " +
                   $"({options.MaxEstimatedCost:F1}). This usually means the query would scan a large " +
                   "table without using an index. Try adding a more selective WHERE clause.";
        }

        try
        {
            var (formatted, rowCount) = await executor.ExecuteReadAsync(decision.RewrittenSql!);

            await audit.LogAsync(new AuditEntry
            {
                ToolName = "query_database",
                CallerId = callerId,
                RequestedSql = sql,
                RewrittenSql = decision.RewrittenSql,
                Outcome = "executed",
                RowsReturned = rowCount,
                DurationMs = stopwatch.ElapsedMilliseconds
            });

            return formatted;
        }
        catch (Exception ex)
        {
            await audit.LogAsync(new AuditEntry
            {
                ToolName = "query_database",
                CallerId = callerId,
                RequestedSql = sql,
                RewrittenSql = decision.RewrittenSql,
                Outcome = "failed",
                RejectionReason = ex.Message,
                DurationMs = stopwatch.ElapsedMilliseconds
            });
            return $"Query failed during execution: {ex.Message}";
        }
    }

    [McpServerTool, Description(
        "List the tables and columns this agent is allowed to query, with column " +
        "types. Call this first if you're unsure what data is available - don't " +
        "guess table or column names.")]
    public async Task<string> GetSchema()
    {
        if (options.AllowedTables.Count == 0)
            return "No tables are currently allowlisted for this agent.";

        var lines = new List<string>();
        foreach (var table in options.AllowedTables.OrderBy(t => t))
        {
            var parts = table.Split('.', 2);
            var schema = parts.Length == 2 ? parts[0] : "dbo";
            var name = parts.Length == 2 ? parts[1] : parts[0];

            var sql = $"""
                SELECT COLUMN_NAME, DATA_TYPE, IS_NULLABLE
                FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = '{schema}' AND TABLE_NAME = '{name}'
                ORDER BY ORDINAL_POSITION
                """;
            var (formatted, _) = await executor.ExecuteReadAsync(sql);

            var writable = options.WritableTables.Contains(table) ? " (writable)" : " (read-only)";
            lines.Add($"### {table}{writable}\n{formatted}\n");
        }

        return string.Join("\n", lines);
    }

    [McpServerTool, Description(
        "Preview a write (INSERT/UPDATE/DELETE) without committing it. Returns the " +
        "number of rows it would affect and a token you must pass to execute_write " +
        "within 5 minutes. Always call this before execute_write - it will be " +
        "rejected without a valid token from this call.")]
    public async Task<string> DryRunWrite(
        [Description("A single INSERT, UPDATE, or DELETE statement.")] string sql,
        [Description("Identifier for who/what is making this call, for audit purposes.")] string callerId)
    {
        var stopwatch = Stopwatch.StartNew();
        var decision = policyEngine.ValidateWrite(sql);

        if (decision.Outcome == PolicyOutcome.Rejected)
        {
            await audit.LogAsync(new AuditEntry
            {
                ToolName = "dry_run_write",
                CallerId = callerId,
                RequestedSql = sql,
                Outcome = "rejected",
                RejectionReason = decision.RejectionReason,
                DurationMs = stopwatch.ElapsedMilliseconds
            });
            return $"Write rejected by policy: {decision.RejectionReason}";
        }

        int affectedRows;
        try
        {
            affectedRows = await executor.EstimateAffectedRowsAsync(decision.RewrittenSql!);
        }
        catch (Exception ex)
        {
            await audit.LogAsync(new AuditEntry
            {
                ToolName = "dry_run_write",
                CallerId = callerId,
                RequestedSql = sql,
                Outcome = "failed",
                RejectionReason = ex.Message,
                DurationMs = stopwatch.ElapsedMilliseconds
            });
            return $"Dry run failed: {ex.Message}";
        }

        if (affectedRows > options.MaxWriteRowsAffected)
        {
            await audit.LogAsync(new AuditEntry
            {
                ToolName = "dry_run_write",
                CallerId = callerId,
                RequestedSql = sql,
                Outcome = "rejected",
                RejectionReason = $"Would affect {affectedRows} rows, exceeding limit {options.MaxWriteRowsAffected}",
                DurationMs = stopwatch.ElapsedMilliseconds
            });
            return $"This write would affect {affectedRows} rows, exceeding the policy limit of " +
                   $"{options.MaxWriteRowsAffected}. Narrow the WHERE clause and try again.";
        }

        var token = tokenStore.Issue(decision.RewrittenSql!, options.DryRunTokenLifetime);

        await audit.LogAsync(new AuditEntry
        {
            ToolName = "dry_run_write",
            CallerId = callerId,
            RequestedSql = sql,
            RewrittenSql = decision.RewrittenSql,
            Outcome = "allowed",
            RowsReturned = affectedRows,
            DurationMs = stopwatch.ElapsedMilliseconds
        });

        return $"""
            Dry run successful. This {decision.StatementType.ToUpperInvariant()} would affect {affectedRows} row(s).
            Token: {token}
            Expires: {DateTimeOffset.UtcNow.Add(options.DryRunTokenLifetime):u}

            To execute this exact statement, call execute_write with this token and the identical SQL.
            """;
    }

    [McpServerTool, Description(
        "Execute a write (INSERT/UPDATE/DELETE) that was already validated via " +
        "dry_run_write. Requires the token from that call and the exact same SQL " +
        "text - any mismatch is rejected. Tokens are single-use and expire after 5 minutes.")]
    public async Task<string> ExecuteWrite(
        [Description("The exact same SQL statement passed to dry_run_write.")] string sql,
        [Description("The token returned by dry_run_write.")] string dryRunToken,
        [Description("Identifier for who/what is making this call, for audit purposes.")] string callerId)
    {
        var stopwatch = Stopwatch.StartNew();

        if (!tokenStore.TryRedeem(dryRunToken, sql, out var rejectionReason))
        {
            await audit.LogAsync(new AuditEntry
            {
                ToolName = "execute_write",
                CallerId = callerId,
                RequestedSql = sql,
                Outcome = "rejected",
                RejectionReason = rejectionReason,
                DurationMs = stopwatch.ElapsedMilliseconds
            });
            return $"Execution rejected: {rejectionReason}";
        }

        // Re-validate even though it passed dry-run - belt and suspenders against
        // any path that might have minted a token without going through policy.
        var decision = policyEngine.ValidateWrite(sql);
        if (decision.Outcome == PolicyOutcome.Rejected)
        {
            await audit.LogAsync(new AuditEntry
            {
                ToolName = "execute_write",
                CallerId = callerId,
                RequestedSql = sql,
                Outcome = "rejected",
                RejectionReason = decision.RejectionReason,
                DurationMs = stopwatch.ElapsedMilliseconds
            });
            return $"Execution rejected by policy re-check: {decision.RejectionReason}";
        }

        try
        {
            var affected = await executor.ExecuteWriteAsync(decision.RewrittenSql!, options.MaxWriteRowsAffected);

            await audit.LogAsync(new AuditEntry
            {
                ToolName = "execute_write",
                CallerId = callerId,
                RequestedSql = sql,
                RewrittenSql = decision.RewrittenSql,
                Outcome = "executed",
                RowsReturned = affected,
                DurationMs = stopwatch.ElapsedMilliseconds
            });

            return $"Executed successfully. {affected} row(s) affected.";
        }
        catch (Exception ex)
        {
            await audit.LogAsync(new AuditEntry
            {
                ToolName = "execute_write",
                CallerId = callerId,
                RequestedSql = sql,
                RewrittenSql = decision.RewrittenSql,
                Outcome = "failed",
                RejectionReason = ex.Message,
                DurationMs = stopwatch.ElapsedMilliseconds
            });
            return $"Execution failed: {ex.Message}";
        }
    }
}
