using System.Text.Json;
using Microsoft.Extensions.Options;
using SpendAnalyzer.Core.Config;
using SpendAnalyzer.Core.Models;
using SpendAnalyzer.Core.Services;

namespace SpendAnalyzer.Worker;

/// <summary>
/// Long-running background service that continuously polls SQS for new
/// PDF processing jobs and runs the full analysis pipeline per job.
///
/// Pipeline per job:
///   1. Dequeue message from SQS
///   2. Mark transaction as Processing in DynamoDB
///   3. Download PDF from S3
///   4. Load user's financial profile (if exists)
///   5. Call Claude to analyze spend
///   6. Call Claude for financial strength assessment (if profile exists)
///   7. Update DynamoDB with results
///   8. Send summary email via SES
///   9. Delete SQS message (commit — prevents re-delivery on success)
///
/// On any failure, the message is NOT deleted. SQS makes it visible again
/// after the visibility timeout, triggering a retry. After maxReceiveCount
/// attempts it goes to the DLQ.
/// </summary>
public class ProcessingWorker(
    IServiceProvider services,
    ILogger<ProcessingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("SpendAnalyzer Worker started, polling for jobs...");

        while (!stoppingToken.IsCancellationRequested)
        {
            // Each batch of messages is processed in its own DI scope so that
            // scoped services (S3Service, DynamoDbService, etc.) are properly
            // created and disposed per processing cycle.
            using var scope = services.CreateScope();
            var sqs = scope.ServiceProvider.GetRequiredService<SqsService>();

            List<(ProcessingJobMessage Job, string ReceiptHandle)> batch;
            try
            {
                // Long-poll: blocks up to 20s if queue is empty — no tight loop
                batch = await sqs.DequeueJobsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error polling SQS, will retry in 10s");
                await Task.Delay(10_000, stoppingToken);
                continue;
            }

            if (batch.Count == 0) continue; // empty poll, long-poll already waited

            // Process each message concurrently within the batch
            var tasks = batch.Select(item => ProcessJobAsync(item.Job, item.ReceiptHandle, stoppingToken));
            await Task.WhenAll(tasks);
        }

        logger.LogInformation("SpendAnalyzer Worker stopping.");
    }

    private async Task ProcessJobAsync(
        ProcessingJobMessage job, string receiptHandle, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var dynamo = scope.ServiceProvider.GetRequiredService<DynamoDbService>();
        var s3 = scope.ServiceProvider.GetRequiredService<S3Service>();
        var claude = scope.ServiceProvider.GetRequiredService<ClaudeService>();
        var ses = scope.ServiceProvider.GetRequiredService<SesService>();
        var sqs = scope.ServiceProvider.GetRequiredService<SqsService>();
        var calculator = scope.ServiceProvider.GetRequiredService<FinancialMetricsCalculator>();
        var appOpts = scope.ServiceProvider.GetRequiredService<IOptions<AppOptions>>().Value;

        logger.LogInformation("Processing job {JobId} for user {UserId}", job.JobId, job.UserId);

        // ── 1. Mark as Processing ─────────────────────────────────────────
        var transaction = await dynamo.GetTransactionAsync(job.UserId, job.JobId, ct);
        if (transaction is null)
        {
            logger.LogWarning("Transaction not found for job {JobId} — skipping", job.JobId);
            await sqs.DeleteMessageAsync(receiptHandle, ct); // don't retry a ghost job
            return;
        }

        transaction.Status = JobStatus.Processing;
        await dynamo.SaveTransactionAsync(transaction, ct);

        try
        {
            // ── 2. Download PDF from S3 ───────────────────────────────────
            logger.LogDebug("Downloading PDF from S3: {S3Key}", job.S3Key);
            var pdfBytes = await s3.DownloadPdfAsync(job.S3Key, ct);

            // Extend SQS visibility — Claude PDF analysis can take 30–60s
            await sqs.ExtendVisibilityAsync(receiptHandle, additionalSeconds: 240, ct);

            // ── 3. Load financial profile ─────────────────────────────────
            var profile = await dynamo.GetProfileAsync(job.UserId, ct);
            var profileContext = profile?.ToAdvisorContext();

            // ── 4. Analyze PDF with Claude ────────────────────────────────
            logger.LogDebug("Sending PDF to Claude for analysis, jobId={JobId}", job.JobId);
            var spendAnalysis = await claude.AnalyzePdfAsync(
                pdfBytes, job.MonthlyIncome, profileContext, ct);

            // ── 5. Extract structured data from Claude's response ─────────
            var (healthScore, expenseProfile) = ExtractStructuredData(spendAnalysis);

            // ── 6. Financial strength assessment (if profile exists) ───────
            string? strengthSummary = null;
            if (profile is not null)
            {
                // Merge this month's expenses into profile for a fresh score
                if (expenseProfile is not null)
                    profile.Expenses = expenseProfile;

                var metrics = calculator.Calculate(profile);
                profile.Metrics = metrics;

                var metricsJson = JsonSerializer.Serialize(metrics, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    WriteIndented = true
                });

                strengthSummary = await claude.AssessFinancialStrengthAsync(
                    profile.ToAdvisorContext(), metricsJson, ct);

                // Persist updated profile with new metrics
                await dynamo.SaveProfileAsync(profile, ct);
                healthScore = metrics.OverallScore;
            }

            // ── 7. Update transaction record ──────────────────────────────
            transaction.Status = JobStatus.Complete;
            transaction.CompletedAt = DateTimeOffset.UtcNow;
            transaction.SpendSummary = spendAnalysis;
            transaction.FinancialStrengthSummary = strengthSummary;
            transaction.OverallHealthScore = healthScore;
            await dynamo.SaveTransactionAsync(transaction, ct);

            // ── 8. Send summary email ─────────────────────────────────────
            await ses.SendAnalysisSummaryAsync(
                job.UserEmail, job.UserId, transaction, appOpts.ApiBaseUrl, ct);

            logger.LogInformation(
                "Job {JobId} completed: score={Score}, email sent to {Email}",
                job.JobId, healthScore, job.UserEmail);

            // ── 9. Delete SQS message — signals successful processing ─────
            await sqs.DeleteMessageAsync(receiptHandle, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Job {JobId} failed", job.JobId);

            // Mark as failed in DynamoDB for visibility
            transaction.Status = JobStatus.Failed;
            transaction.FailureReason = $"{ex.GetType().Name}: {ex.Message}";
            try { await dynamo.SaveTransactionAsync(transaction, ct); }
            catch (Exception dbEx)
            {
                logger.LogError(dbEx, "Could not update failed status for job {JobId}", job.JobId);
            }

            // DO NOT delete the SQS message — let it become visible again for retry.
            // After maxReceiveCount retries it goes to the DLQ for human inspection.
        }
    }

    /// <summary>
    /// Extracts the JSON block Claude appends at the end of its PDF analysis.
    /// Returns (healthScore, expenseProfile) — both nullable if parsing fails.
    /// Parsing failure is non-fatal: we still have the full text analysis.
    /// </summary>
    private (int? healthScore, ExpenseProfile? expenses) ExtractStructuredData(string analysisText)
    {
        try
        {
            // Claude appends a JSON block at the end — find it
            var jsonStart = analysisText.LastIndexOf('{');
            var jsonEnd = analysisText.LastIndexOf('}');
            if (jsonStart < 0 || jsonEnd < 0 || jsonEnd < jsonStart)
                return (null, null);

            var jsonSlice = analysisText[jsonStart..(jsonEnd + 1)];
            var doc = JsonDocument.Parse(jsonSlice);
            var root = doc.RootElement;

            int? score = null;
            if (root.TryGetProperty("savingsRate", out var sr) && sr.TryGetDecimal(out var savingsRate))
                score = Math.Clamp((int)(savingsRate * 100), 0, 100);

            ExpenseProfile? expenses = null;
            if (root.TryGetProperty("categories", out var cats))
            {
                expenses = new ExpenseProfile();
                foreach (var cat in cats.EnumerateArray())
                {
                    var name = cat.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var amount = cat.TryGetProperty("amount", out var a) && a.TryGetDecimal(out var d) ? d : 0;
                    var type = cat.TryGetProperty("type", out var t) ? t.GetString() : "discretionary";
                    var entry = new ExpenseCategory { Name = name, Amount = amount };
                    switch (type)
                    {
                        case "fixed": expenses.Fixed.Add(entry); break;
                        case "necessary": expenses.VariableNecessary.Add(entry); break;
                        default: expenses.VariableDiscretionary.Add(entry); break;
                    }
                }
            }

            return (score, expenses);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not extract structured data from Claude response — using text only");
            return (null, null);
        }
    }
}
