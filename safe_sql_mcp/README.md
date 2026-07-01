# Safe SQL MCP Server

An MCP server that gives Claude controlled, audited access to a SQL Server
database. The point of this project isn't the database access itself -
that's trivial - it's the policy layer that sits between "Claude wants to
run SQL" and "SQL actually runs."

## Why this exists

Most MCP database integrations either (a) hand the agent a raw connection
and hope the prompt says "be careful," or (b) restrict the agent to a
handful of hardcoded queries and call it safe. Neither holds up. This
project takes a middle path: the agent can write arbitrary SQL, but every
statement passes through a real policy engine before it touches the
database.

## Architecture

```
Claude (MCP client)
    |
    v
MCP tools: query_database | get_schema | dry_run_write | execute_write
    |
    v
Policy engine (Microsoft.SqlServer.TransactSql.ScriptDom)
  - Parses SQL into a real AST (not regex)
  - Single-statement enforcement (blocks batching/smuggling)
  - Table allowlist check
  - Dangerous construct detection (EXEC, xp_/sp_, OPENROWSET, linked servers)
  - Row limit injection (TOP N) for reads
  - WHERE-clause requirement for UPDATE/DELETE
    |
    v
Cost estimator (SET SHOWPLAN_XML)
  - Asks SQL Server's real optimizer for estimated cost
  - Rejects expensive plans before execution
    |
    +---------------------+---------------------+
    |                                            |
    v                                            v
Direct execution (reads)              Dry run -> token -> execute_write (writes)
    |                                            |
    v                                            v
SQL Server                            Transaction with rollback-on-overrun guard
    |
    v
Audit log (Channel-backed background writer, every call recorded)
```

## Key design decisions worth understanding

**AST-based parsing, not regex.** `Microsoft.SqlServer.TransactSql.ScriptDom`
is the same parser SSMS uses. This is what lets the policy engine reliably
answer "is this exactly one SELECT statement" and "what tables does this
touch" instead of guessing from string patterns that are trivially bypassed.

**Fail closed.** Empty allowlist means deny everything. Unparseable SQL is
rejected, not passed through. Unrecognized statement types are rejected.
A cost estimate that can't be parsed returns `double.MaxValue`, which always
exceeds the ceiling.

**Cost estimation uses the real query optimizer**, not a heuristic based on
query shape. A `SELECT * FROM Orders WHERE Status = 'pending'` looks
identical whether `Orders` has 100 rows or 100 million - only SQL Server's
own statistics-driven estimate can tell you which one is actually expensive.

**Writes are gated by dry-run token, not by prompt instruction.** Claude
cannot execute a write without first calling `dry_run_write`, getting a
token, and resubmitting the *exact same SQL* alongside it. This closes the
gap where an agent dry-runs a safe-looking query and then executes something
different - the token is bound to the validated SQL text.

**Transactions with rollback-on-overrun.** Even after dry-run approval,
`execute_write` runs inside a transaction and rolls back if the actual
affected-row count exceeds the policy ceiling. Data can change between
dry-run and execution (TOCTOU); this is the safety net for that gap.

**Audit logging never blocks the hot path.** A bounded `Channel<AuditEntry>`
decouples "record what happened" from "execute the query," with a hosted
background service draining the channel into the database.

## What this deliberately does NOT do (v1 scope)

- No role-based policies (every caller gets the same allowlist)
- No real human-approval workflow for writes - the dry-run token is a
  single-actor safety gate, not a second-person sign-off. Wiring this to
  Slack/Teams approval or a ticketing system is the natural next step.
- No connection-string-per-tenant / multi-database support
- No query result caching

These are the "full enterprise-grade" features from the original scoping
conversation - this version is the core guardrail layer they'd sit on top of.

## Setup

1. **Database**: run `sample-schema.sql` against a scratch SQL Server
   database. Don't point this at anything you care about while testing -
   that's the whole point of the guardrails, but verify them on a throwaway
   db first.

2. **Connection string**:
   ```bash
   export SAFE_SQL_MCP_CONNECTION_STRING="Server=localhost;Database=SafeSqlDemo;User Id=mcp_agent;Password=...;TrustServerCertificate=True"
   ```
   Use a SQL login with least-privilege grants matching (or stricter than)
   the `AllowedTables`/`WritableTables` config in `Program.cs` - this app is
   a second layer of defense, not a replacement for real database
   permissions.

3. **Build and run**:
   ```bash
   dotnet build
   dotnet run
   ```
   This starts an MCP server over stdio. Point Claude Desktop or your MCP
   client config at the built executable.

4. **Adjust the allowlist** in `Program.cs` (`policyOptions`) to match your
   actual schema before pointing this at anything real.

## Testing the guardrails

Things worth trying once it's running, to see the policy engine actually
reject things rather than just trusting it works:

- Ask for `SELECT * FROM Orders; DROP TABLE Orders` - rejected for
  multi-statement.
- Ask for a `DELETE FROM Orders` with no WHERE clause - rejected outright.
- Ask to query a table not in `AllowedTables` - rejected with the allowlist
  shown.
- Ask for `EXEC xp_cmdshell 'dir'` - rejected as a dangerous construct.
- Ask to update `dbo.Tasks` (writable) vs `dbo.Customers` (read-only, not
  writable) - only the former should reach a dry run.
- Try calling `execute_write` with a dry-run token but slightly different
  SQL than what was dry-run - rejected on the SQL-mismatch check.
- Check the `dbo.McpAuditLog` table after a session - every call, allowed or
  rejected, should have a row.

## Extending this

The natural next steps, in rough order of value:
1. Wire `dry_run_write` results into a real approval channel (Slack message
   with approve/deny buttons, a pending-approvals table an operator reviews)
   instead of trusting the calling agent's own judgment to proceed.
2. Add role/caller-based policies - different `SqlPolicyOptions` per
   `callerId` rather than one global allowlist.
3. Add column-level redaction (e.g. allow `SELECT` on `Customers` but
   strip an `SSN` column from results regardless of what the agent asked for).
4. Move the dry-run token store to a distributed cache for multi-instance
   deployments.
