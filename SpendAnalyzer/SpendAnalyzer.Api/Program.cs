using SpendAnalyzer.Core;
using SpendAnalyzer.Api.Middleware;

var builder = WebApplication.CreateBuilder(args);

// ── Core services (AWS + Claude + all shared services) ─────────────────────
builder.Services.AddSpendAnalyzerCore(builder.Configuration);

// ── API services ───────────────────────────────────────────────────────────
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new()
    {
        Title = "SpendAnalyzer API",
        Version = "v1",
        Description = "AI-powered financial advisor — upload credit card statements, " +
                      "build your financial profile, and chat with your advisor."
    });
});

// ── CORS — allow Angular dev server and production domain ──────────────────
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        var origins = builder.Configuration
            .GetSection("App:AllowedOrigins")
            .Get<string[]>() ?? ["http://localhost:4200"];
        policy.WithOrigins(origins)
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});

// ── Health checks — used by Kubernetes liveness/readiness probes ───────────
builder.Services.AddHealthChecks();

var app = builder.Build();

// ── Middleware pipeline ────────────────────────────────────────────────────
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "SpendAnalyzer API v1"));
}

app.UseMiddleware<ErrorHandlingMiddleware>();
app.UseCors("AllowFrontend");
app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();
