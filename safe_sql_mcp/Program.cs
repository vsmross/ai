using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SafeSqlMcp.Data;
using SafeSqlMcp.Models;
using SafeSqlMcp.Policy;
using SafeSqlMcp.Services;

var builder = Host.CreateApplicationBuilder(args);

// ---- Policy configuration ----
// In a real deployment, load this from appsettings.json / a secrets manager.
// Hardcoded here so the allowlist intent is visible in one place for review.
var connectionString = Environment.GetEnvironmentVariable("SAFE_SQL_MCP_CONNECTION_STRING")
    ?? throw new InvalidOperationException("Set SAFE_SQL_MCP_CONNECTION_STRING environment variable.");

var policyOptions = new SqlPolicyOptions
{
    ConnectionString = connectionString,
    AllowedTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
		"dbo.Categories",
		"dbo.Employees",
		"dbo.Customers",
        "dbo.Orders",
		"dbo.Order Details",
        "dbo.Products",
		"dbo.Region",
		"dbo.Shippers",
		"dob.Suppliers",
		"dbo.Tasks",
		"dbo.Territories"
	},
    WritableTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "dbo.Tasks", // deliberately narrow - writes start scoped to one low-risk table
		"dbo.Customers",
		"dbo.Employees"
	},
    DefaultRowLimit = 200,
    MaxRowLimit = 5000,
    MaxEstimatedCost = 50.0,
    DryRunTokenLifetime = TimeSpan.FromMinutes(5),
    MaxWriteRowsAffected = 500
};

// ---- DI registration ----
builder.Services.AddSingleton(policyOptions);
builder.Services.AddSingleton(new SqlPolicyEngine(policyOptions));
builder.Services.AddSingleton(new QueryCostEstimator(connectionString));
builder.Services.AddSingleton(new SqlExecutor(connectionString));
builder.Services.AddSingleton<DryRunTokenStore>();

// Bounded channel for audit logging - backpressure rather than unbounded memory growth
// under sustained load. 10k entries gives a generous buffer before producers would block.
var auditChannel = Channel.CreateBounded<AuditEntry>(new BoundedChannelOptions(10_000)
{
    FullMode = BoundedChannelFullMode.Wait
});
builder.Services.AddSingleton(auditChannel);
builder.Services.AddSingleton<AuditLogger>();
builder.Services.AddHostedService(sp =>
    new AuditLogWriter(auditChannel, connectionString, sp.GetRequiredService<ILogger<AuditLogWriter>>()));

// Periodic sweep of expired dry-run tokens to bound memory.
builder.Services.AddHostedService<TokenEvictionService>();

// ---- MCP server ----
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

builder.Logging.AddConsole(options =>
{
    // MCP over stdio uses stdout for protocol messages - logs must go to stderr.
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

var app = builder.Build();
await app.RunAsync();

/// <summary>Sweeps expired dry-run tokens periodically so abandoned tokens don't
/// accumulate indefinitely in memory.</summary>
public class TokenEvictionService(SafeSqlMcp.Services.DryRunTokenStore store) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            store.EvictExpired();
    }
}
