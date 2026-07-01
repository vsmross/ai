namespace SafeSqlMcp.Models;

/// <summary>
/// The tunable safety policy. In production this would be loaded from
/// appsettings.json or a config table, not hardcoded - but the shape
/// matters more than the source for this project.
/// </summary>
public class SqlPolicyOptions
{
    /// <summary>Schema.Table names the agent is allowed to touch at all.
    /// Empty = deny everything (fail closed).</summary>
    public HashSet<string> AllowedTables { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tables writes are permitted against. Must be a subset of AllowedTables.
    /// Empty = read-only mode, writes always rejected regardless of dry-run/approval.</summary>
    public HashSet<string> WritableTables { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Hard ceiling injected as TOP N when a SELECT doesn't specify one.</summary>
    public int DefaultRowLimit { get; init; } = 200;

    /// <summary>Absolute max - even an explicit TOP/OFFSET-FETCH above this gets clamped.</summary>
    public int MaxRowLimit { get; init; } = 5000;

    /// <summary>SQL Server estimated subtree cost above which a query is rejected
    /// before execution. This is "query bucks", not seconds - calibrate against
    /// your own workload. 50-100 is a reasonable starting ceiling for an OLTP db.</summary>
    public double MaxEstimatedCost { get; init; } = 50.0;

    /// <summary>How long a dry-run token remains valid before execute_write rejects it.</summary>
    public TimeSpan DryRunTokenLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Max rows a single write statement may affect, even after approval.</summary>
    public int MaxWriteRowsAffected { get; init; } = 500;

    /// <summary>Connection string for the target database. Should be a SQL login with
    /// least-privilege grants - this app does NOT substitute for real DB permissions,
    /// it's a second layer on top of them.</summary>
    public required string ConnectionString { get; init; }
}
