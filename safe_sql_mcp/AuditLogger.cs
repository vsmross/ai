using System.Threading.Channels;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SafeSqlMcp.Models;

namespace SafeSqlMcp.Services;

/// <summary>
/// Writes an audit record for every policy decision and execution. Uses a bounded
/// Channel so the calling tool never blocks on the audit write - we don't want a
/// slow/unavailable audit table to make the agent feel unresponsive - but the
/// channel is bounded and the writer is a hosted background service, so records
/// are not silently dropped under normal operation (they queue; only under
/// sustained extreme load would the bounded channel start blocking producers,
/// which is the deliberate backpressure trade-off here).
/// </summary>
public class AuditLogger(Channel<AuditEntry> channel)
{
    public ValueTask LogAsync(AuditEntry entry) => channel.Writer.WriteAsync(entry);
}

public class AuditLogWriter(Channel<AuditEntry> channel, string connectionString, ILogger<AuditLogWriter> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await EnsureTableExistsAsync(stoppingToken);

        await foreach (var entry in channel.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await WriteEntryAsync(entry, stoppingToken);
            }
            catch (Exception ex)
            {
                // Audit failures must not crash the server or silently vanish -
                // log loudly to the host's own logging pipeline as a fallback.
                logger.LogError(ex, "Failed to write audit entry {EntryId} for tool {Tool}", entry.Id, entry.ToolName);
            }
        }
    }

    private async Task EnsureTableExistsAsync(CancellationToken ct)
    {
        const string ddl = """
            IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'McpAuditLog')
            CREATE TABLE dbo.McpAuditLog (
                Id              CHAR(32)         NOT NULL PRIMARY KEY,
                Timestamp       DATETIMEOFFSET   NOT NULL,
                ToolName        NVARCHAR(100)    NOT NULL,
                CallerId        NVARCHAR(200)    NOT NULL,
                RequestedSql    NVARCHAR(MAX)    NOT NULL,
                RewrittenSql    NVARCHAR(MAX)    NULL,
                Outcome         NVARCHAR(20)     NOT NULL,
                RejectionReason NVARCHAR(1000)   NULL,
                RowsReturned    INT              NULL,
                DurationMs      BIGINT           NOT NULL
            )
            """;

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var cmd = new SqlCommand(ddl, connection);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task WriteEntryAsync(AuditEntry entry, CancellationToken ct)
    {
        const string insert = """
            INSERT INTO dbo.McpAuditLog
                (Id, Timestamp, ToolName, CallerId, RequestedSql, RewrittenSql, Outcome, RejectionReason, RowsReturned, DurationMs)
            VALUES
                (@Id, @Timestamp, @ToolName, @CallerId, @RequestedSql, @RewrittenSql, @Outcome, @RejectionReason, @RowsReturned, @DurationMs)
            """;

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var cmd = new SqlCommand(insert, connection);

        cmd.Parameters.AddWithValue("@Id", entry.Id);
        cmd.Parameters.AddWithValue("@Timestamp", entry.Timestamp);
        cmd.Parameters.AddWithValue("@ToolName", entry.ToolName);
        cmd.Parameters.AddWithValue("@CallerId", entry.CallerId);
        cmd.Parameters.AddWithValue("@RequestedSql", entry.RequestedSql);
        cmd.Parameters.AddWithValue("@RewrittenSql", (object?)entry.RewrittenSql ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Outcome", entry.Outcome);
        cmd.Parameters.AddWithValue("@RejectionReason", (object?)entry.RejectionReason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@RowsReturned", (object?)entry.RowsReturned ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@DurationMs", entry.DurationMs);

        await cmd.ExecuteNonQueryAsync(ct);
    }
}
