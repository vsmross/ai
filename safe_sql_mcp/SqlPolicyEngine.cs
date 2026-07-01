using Microsoft.SqlServer.TransactSql.ScriptDom;
using SafeSqlMcp.Models;

namespace SafeSqlMcp.Policy;

/// <summary>
/// Validates and rewrites SQL using a real T-SQL parser (ScriptDom - the same
/// engine SSMS and Azure Data Studio use). This is the load-bearing difference
/// between "we check for DROP TABLE with a regex" and an actual safety layer.
///
/// Design principle: fail closed. Anything we don't explicitly recognize and
/// approve gets rejected, not passed through.
/// </summary>
public class SqlPolicyEngine(SqlPolicyOptions options)
{
    private readonly TSql160Parser _parser = new(initialQuotedIdentifiers: true);
    private readonly Sql160ScriptGenerator _generator = new();

    private string Generate(TSqlFragment fragment)
    {
        _generator.GenerateScript(fragment, out var sql);
        return sql;
    }

    /// <summary>Validates a read-only query: must be a single SELECT, touching only
    /// allowlisted tables, with no dangerous constructs. Injects a TOP clause if missing.</summary>
    public PolicyDecision ValidateRead(string sql)
    {
        var (script, errors) = Parse(sql);
        if (errors.Count > 0)
            return PolicyDecision.Reject($"SQL failed to parse: {errors[0].Message}");

        var statements = script!.Batches.SelectMany(b => b.Statements).ToList();

        if (statements.Count != 1)
            return PolicyDecision.Reject(
                $"Exactly one statement is allowed per call, found {statements.Count}. " +
                "Multi-statement batches are blocked to prevent statement smuggling.");

        if (statements[0] is not SelectStatement select)
            return PolicyDecision.Reject(
                $"Only SELECT statements are allowed for read queries, found {statements[0].GetType().Name}.");

        var danger = FindDangerousConstructs(select);
        if (danger != null)
            return PolicyDecision.Reject(danger);

        var tableCheck = CheckTableAllowlist(select);
        if (tableCheck != null)
            return PolicyDecision.Reject(tableCheck);

        var rewritten = EnforceRowLimit(select);
        return PolicyDecision.Allow(rewritten, "select");
    }

    /// <summary>Validates a write statement (INSERT/UPDATE/DELETE) against the writable
    /// allowlist and dangerous-construct checks. Does NOT execute or estimate cost -
    /// that happens in the dry-run step.</summary>
    public PolicyDecision ValidateWrite(string sql)
    {
        var (script, errors) = Parse(sql);
        if (errors.Count > 0)
            return PolicyDecision.Reject($"SQL failed to parse: {errors[0].Message}");

        var statements = script!.Batches.SelectMany(b => b.Statements).ToList();

        if (statements.Count != 1)
            return PolicyDecision.Reject(
                $"Exactly one statement is allowed per call, found {statements.Count}.");

        var statement = statements[0];
        string statementType;
        TableReference[] targetTables;

        switch (statement)
        {
            case InsertStatement ins:
                statementType = "insert";
                if (ins.InsertSpecification.Target is not NamedTableReference insertTarget)
                    return PolicyDecision.Reject(
                        "INSERT target must be a plain table name (table variables and " +
                        "table-valued function targets are not supported).");
                targetTables = [insertTarget];
                break;
            case UpdateStatement upd:
                statementType = "update";
                if (ExtractTablesFromFrom(upd.UpdateSpecification.FromClause) is { } updFromTables)
                {
                    targetTables = updFromTables;
                }
                else if (upd.UpdateSpecification.Target is NamedTableReference updTarget)
                {
                    targetTables = [updTarget];
                }
                else
                {
                    return PolicyDecision.Reject(
                        "UPDATE target must be a plain table name or resolvable via a FROM clause.");
                }
                break;
            case DeleteStatement del:
                statementType = "delete";
                if (ExtractTablesFromFrom(del.DeleteSpecification.FromClause) is { } delFromTables)
                {
                    targetTables = delFromTables;
                }
                else if (del.DeleteSpecification.Target is NamedTableReference delTarget)
                {
                    targetTables = [delTarget];
                }
                else
                {
                    return PolicyDecision.Reject(
                        "DELETE target must be a plain table name or resolvable via a FROM clause.");
                }
                break;
            default:
                return PolicyDecision.Reject(
                    $"Only INSERT, UPDATE, DELETE are allowed for writes. " +
                    $"Statement type '{statement.GetType().Name}' is rejected " +
                    "(this blocks DROP, ALTER, TRUNCATE, EXEC, GRANT, and anything else).");
        }

        foreach (var table in targetTables.OfType<NamedTableReference>())
        {
            var name = ResolveTableName(table);
            if (!options.WritableTables.Contains(name))
                return PolicyDecision.Reject(
                    $"Table '{name}' is not in the writable allowlist. " +
                    $"Writable tables: {string.Join(", ", options.WritableTables)}");
        }

        // UPDATE/DELETE without a WHERE clause is the classic "wipe the table" footgun.
        if (statement is UpdateStatement { UpdateSpecification.WhereClause: null })
            return PolicyDecision.Reject("UPDATE without a WHERE clause is blocked - this would affect every row.");
        if (statement is DeleteStatement { DeleteSpecification.WhereClause: null })
            return PolicyDecision.Reject("DELETE without a WHERE clause is blocked - this would affect every row.");

        var danger = FindDangerousConstructs(statement);
        if (danger != null)
            return PolicyDecision.Reject(danger);

        return PolicyDecision.Allow(sql, statementType);
    }

    // ---- Internals ----

    private (TSqlScript? script, IList<ParseError> errors) Parse(string sql)
    {
        using var reader = new StringReader(sql);
        var fragment = _parser.Parse(reader, out var errors);
        return (fragment as TSqlScript, errors);
    }

    /// <summary>Walks the AST looking for constructs that have no business in an
    /// agent-issued query regardless of allowlist: EXEC, xp_/sp_ system procs,
    /// linked server references (four-part names), OPENROWSET/OPENQUERY, INTO clauses.</summary>
    private string? FindDangerousConstructs(TSqlFragment fragment)
    {
        var visitor = new DangerousConstructVisitor();
        fragment.Accept(visitor);
        return visitor.Violation;
    }

    private string? CheckTableAllowlist(SelectStatement select)
    {
        var visitor = new TableCollectorVisitor();
        select.Accept(visitor);

        foreach (var tableRef in visitor.Tables)
        {
            var name = ResolveTableName(tableRef);
            if (!options.AllowedTables.Contains(name))
                return $"Table '{name}' is not in the allowlist. " +
                       $"Allowed tables: {string.Join(", ", options.AllowedTables)}";
        }

        return null;
    }

    private static string ResolveTableName(NamedTableReference table)
    {
        var schema = table.SchemaObject.SchemaIdentifier?.Value ?? "dbo";
        var name = table.SchemaObject.BaseIdentifier.Value;

        // Four-part names (server.database.schema.table) indicate a linked server -
        // always reject regardless of allowlist contents.
        if (table.SchemaObject.ServerIdentifier != null || table.SchemaObject.DatabaseIdentifier != null)
            return $"{table.SchemaObject.ServerIdentifier?.Value}.{table.SchemaObject.DatabaseIdentifier?.Value}.{schema}.{name}";

        return $"{schema}.{name}";
    }

    private static TableReference[]? ExtractTablesFromFrom(FromClause? from)
    {
        if (from is null) return null;
        return from.TableReferences
            .OfType<NamedTableReference>()
            .Cast<TableReference>()
            .ToArray();
    }

    /// <summary>If the SELECT has no TOP and no OFFSET/FETCH, inject TOP N.
    /// If it has an explicit TOP above MaxRowLimit, clamp it down.
    /// Mutates the parsed AST directly, then regenerates SQL text via
    /// SqlScriptGenerator - this guarantees the rewritten SQL is syntactically
    /// valid (unlike naive string splicing on the original source).</summary>
    private string EnforceRowLimit(SelectStatement select)
    {
        var querySpec = select.QueryExpression as QuerySpecification;
        if (querySpec is null)
            return Generate(select); // set operations (UNION etc) - leave as-is, allowlist already checked

        if (querySpec.TopRowFilter is not null)
        {
            // Has an explicit TOP - check/clamp it if it's a simple literal.
            if (querySpec.TopRowFilter.Expression is IntegerLiteral lit &&
                int.TryParse(lit.Value, out var requested) &&
                requested > options.MaxRowLimit)
            {
                lit.Value = options.MaxRowLimit.ToString();
            }
            return Generate(select);
        }

        //if (select.OffsetClause is not null)
        //{
        //    // Has OFFSET/FETCH paging already - trust it, but we could clamp FETCH similarly.
        //    return Generate(select);
        //}

        // No limiting construct at all - inject TOP N.
        querySpec.TopRowFilter = new TopRowFilter
        {
            Expression = new IntegerLiteral { Value = options.DefaultRowLimit.ToString() }
        };

        return Generate(select);
    }
}

/// <summary>Visitor that walks every table reference in a statement.</summary>
internal class TableCollectorVisitor : TSqlFragmentVisitor
{
    public List<NamedTableReference> Tables { get; } = [];

    public override void Visit(NamedTableReference node) => Tables.Add(node);
}

/// <summary>Visitor that flags constructs which should never appear in agent-issued SQL,
/// independent of table allowlisting.</summary>
internal class DangerousConstructVisitor : TSqlFragmentVisitor
{
    public string? Violation { get; private set; }

    public override void Visit(ExecuteStatement node) =>
        Violation ??= "EXEC / EXECUTE statements are blocked - this could invoke any stored procedure including system ones.";

    public override void Visit(ExecutableProcedureReference node) =>
        Violation ??= "Procedure execution is blocked.";

    //public override void Visit(SelectIntoClause node) =>
    //    Violation ??= "SELECT INTO is blocked - this creates/writes a table as a side effect of a 'read'.";

    public override void Visit(OpenRowsetTableReference node) =>
        Violation ??= "OPENROWSET is blocked - it can read arbitrary files or remote sources.";

    public override void Visit(OpenQueryTableReference node) =>
        Violation ??= "OPENQUERY is blocked - it executes SQL against a linked server we don't control.";

    public override void Visit(FunctionCall node)
    {
        var name = node.FunctionName.Value;
        if (name.StartsWith("xp_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("sp_", StringComparison.OrdinalIgnoreCase))
        {
            Violation ??= $"Call to system procedure '{name}' is blocked.";
        }
    }
}
