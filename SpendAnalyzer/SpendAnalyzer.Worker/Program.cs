using SpendAnalyzer.Core;
using SpendAnalyzer.Worker;

var builder = Host.CreateApplicationBuilder(args);

// ── Core services (AWS + Claude + all shared services) ─────────────────────
builder.Services.AddSpendAnalyzerCore(builder.Configuration);

// ── Register the background worker ────────────────────────────────────────
builder.Services.AddHostedService<ProcessingWorker>();

// ── Health checks — Kubernetes readiness probe hits /health ───────────────
//builder.Services.AddHealthChecks();

var host = builder.Build();
await host.RunAsync();
