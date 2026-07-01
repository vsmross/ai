using System.Collections.Concurrent;
using SafeSqlMcp.Models;

namespace SafeSqlMcp.Services;

/// <summary>
/// Holds validated-but-not-executed write statements behind a single-use token.
/// execute_write must present a token minted by dry_run_write within its lifetime,
/// and the SQL it submits must match exactly what was validated - this prevents
/// a "dry run this safe query, then execute a different one" swap.
///
/// In-memory only: fine for a single-instance MCP server. For multi-instance
/// deployments, back this with Redis/distributed cache keyed the same way.
/// </summary>
public class DryRunTokenStore
{
    private record Entry(string Sql, DateTimeOffset ExpiresAt);

    private readonly ConcurrentDictionary<string, Entry> _tokens = new();

    public string Issue(string validatedSql, TimeSpan lifetime)
    {
        var token = Guid.NewGuid().ToString("N");
        _tokens[token] = new Entry(validatedSql, DateTimeOffset.UtcNow.Add(lifetime));
        return token;
    }

    /// <summary>Validates and consumes a token. Returns false if expired, unknown,
    /// or if the SQL doesn't match what was originally dry-run (anti-swap check).
    /// Single-use: a successful redeem removes the token even if the caller never
    /// actually executes (forces a fresh dry run on retry, which is the safe default).</summary>
    public bool TryRedeem(string token, string sqlToExecute, out string? rejectionReason)
    {
        if (!_tokens.TryRemove(token, out var entry))
        {
            rejectionReason = "Dry-run token not found or already used.";
            return false;
        }

        if (entry.ExpiresAt < DateTimeOffset.UtcNow)
        {
            rejectionReason = "Dry-run token has expired. Run dry_run_write again.";
            return false;
        }

        if (!string.Equals(entry.Sql.Trim(), sqlToExecute.Trim(), StringComparison.Ordinal))
        {
            rejectionReason = "SQL submitted to execute_write does not match the SQL that was dry-run. " +
                               "Re-run dry_run_write with the exact statement you intend to execute.";
            return false;
        }

        rejectionReason = null;
        return true;
    }

    /// <summary>Background sweep to avoid unbounded growth from abandoned tokens.</summary>
    public void EvictExpired()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kvp in _tokens)
            if (kvp.Value.ExpiresAt < now)
                _tokens.TryRemove(kvp.Key, out _);
    }
}
