using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SpendAnalyzer.Core.Config;
using SpendAnalyzer.Core.Models;
using SpendAnalyzer.Core.Services;

namespace SpendAnalyzer.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class UploadController(
    S3Service s3,
    SqsService sqs,
    DynamoDbService dynamo,
    IOptions<AppOptions> appOpts,
    ILogger<UploadController> logger) : ControllerBase
{
    private readonly AppOptions _appOpts = appOpts.Value;

    /// <summary>
    /// Upload a credit card statement PDF for analysis.
    /// Returns 202 immediately — analysis happens asynchronously.
    /// The user receives an email when complete.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(UploadResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UploadStatement(
        [FromForm] UploadRequest request,
        CancellationToken ct)
    {
        // ── Validation ────────────────────────────────────────────────────
        var validationError = ValidateUpload(request);
        if (validationError != null)
            return BadRequest(new { error = validationError });

        // ── In production, userId comes from JWT claims (auth middleware).
        // ── For now, accept it from the request for development simplicity.
        var userId = request.UserId;
        var jobId = Guid.NewGuid().ToString("N");

        logger.LogInformation("Upload started: userId={UserId}, jobId={JobId}, file={File}",
            userId, jobId, request.File.FileName);

        // ── Store PDF in S3 ───────────────────────────────────────────────
        await using var stream = request.File.OpenReadStream();
        var s3Key = await s3.UploadPdfAsync(userId, jobId, stream, request.File.FileName, ct);

        // ── Write initial transaction record ──────────────────────────────
        var transaction = new ProcessingTransaction
        {
            UserId = userId,
            JobId = jobId,
            FileName = request.File.FileName,
            FileSizeBytes = request.File.Length,
            S3Key = s3Key,
            Status = JobStatus.Queued,
            MonthlyIncomeAtUpload = request.MonthlyIncome,
            StatementMonth = request.StatementMonth
        };
        await dynamo.SaveTransactionAsync(transaction, ct);

        // ── Enqueue processing job ────────────────────────────────────────
        await sqs.EnqueueJobAsync(new ProcessingJobMessage
        {
            JobId = jobId,
            UserId = userId,
            UserEmail = request.UserEmail,
            S3Key = s3Key,
            FileName = request.File.FileName,
            FileSizeBytes = request.File.Length,
            MonthlyIncome = request.MonthlyIncome,
            StatementMonth = request.StatementMonth
        }, ct);

        logger.LogInformation("Job enqueued: jobId={JobId}", jobId);

        var response = new UploadResponse
        {
            JobId = jobId,
            StatusCheckUrl = $"{Request.Scheme}://{Request.Host}/api/jobs/{jobId}/status"
        };

        return Accepted(response);
    }

    private string? ValidateUpload(UploadRequest request)
    {
        if (request.File is null || request.File.Length == 0)
            return "No file uploaded.";

        var maxBytes = _appOpts.MaxFileSizeMb * 1024 * 1024;
        if (request.File.Length > maxBytes)
            return $"File exceeds the {_appOpts.MaxFileSizeMb}MB limit.";

        if (!_appOpts.AllowedFileTypes.Contains(request.File.ContentType, StringComparer.OrdinalIgnoreCase))
            return $"Only PDF files are accepted. Got: {request.File.ContentType}";

        if (request.MonthlyIncome <= 0)
            return "Monthly income must be a positive number.";

        if (string.IsNullOrWhiteSpace(request.UserEmail))
            return "User email is required for sending the analysis summary.";

        return null;
    }
}

public class UploadRequest
{
    public IFormFile File { get; set; } = null!;
    public string UserId { get; set; } = string.Empty;
    public string UserEmail { get; set; } = string.Empty;
    public decimal MonthlyIncome { get; set; }
    public string? StatementMonth { get; set; } // e.g. "2024-11" — optional
}
