namespace SafeSqlMcp.Models;

public enum PolicyOutcome
{
    Allowed,
    Rejected
}

/// <summary>Result of running a raw SQL string through the policy engine.</summary>
public class PolicyDecision
{
    public PolicyOutcome Outcome { get; init; }
    public string? RejectionReason { get; init; }

    /// <summary>The (possibly rewritten - e.g. TOP injected) SQL that is safe to execute.
    /// Null if rejected.</summary>
    public string? RewrittenSql { get; init; }

    public string StatementType { get; init; } = "unknown"; // select | insert | update | delete

    public static PolicyDecision Allow(string rewrittenSql, string statementType) => new()
    {
        Outcome = PolicyOutcome.Allowed,
        RewrittenSql = rewrittenSql,
        StatementType = statementType
    };

    public static PolicyDecision Reject(string reason) => new()
    {
        Outcome = PolicyOutcome.Rejected,
        RejectionReason = reason
    };
}

/// <summary>A pending write that has been validated and cost-estimated but not executed.
/// Caller must present the Token back to execute_write within the configured lifetime.</summary>
public class DryRunResult
{
    public required string Token { get; init; }
    public required string RewrittenSql { get; init; }
    public required int EstimatedRowsAffected { get; init; }
    public required double EstimatedCost { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    public string? SamplePreview { get; init; }
}

public class AuditEntry
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public required string ToolName { get; init; }
    public required string CallerId { get; init; }
    public required string RequestedSql { get; init; }
    public string? RewrittenSql { get; init; }
    public required string Outcome { get; init; } // allowed | rejected | executed | failed
    public string? RejectionReason { get; init; }
    public int? RowsReturned { get; init; }
    public long DurationMs { get; init; }
}
