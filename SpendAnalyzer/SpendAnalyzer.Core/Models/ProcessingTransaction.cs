namespace SpendAnalyzer.Core.Models;

/// <summary>
/// Stored in DynamoDB after each PDF processing job completes.
/// PK = UserId (partition key), SK = JobId (sort key).
/// This allows efficient queries like "get all jobs for user X".
/// </summary>
public class ProcessingTransaction
{
    // DynamoDB keys
    public string UserId { get; set; } = string.Empty;
    public string JobId { get; set; } = Guid.NewGuid().ToString("N");

    // File metadata
    public string FileName { get; set; } = string.Empty;
    public string FileType { get; set; } = "application/pdf";
    public long FileSizeBytes { get; set; }
    public string S3Key { get; set; } = string.Empty;

    // Processing state
    public JobStatus Status { get; set; } = JobStatus.Queued;
    public DateTimeOffset TransactionTime { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public string? FailureReason { get; set; }

    // Analysis results
    public string? SpendSummary { get; set; }           // Claude's full analysis
    public string? FinancialStrengthSummary { get; set; } // strength tier assessment
    public int? OverallHealthScore { get; set; }

    // User context at time of upload
    public decimal MonthlyIncomeAtUpload { get; set; }
    public string? StatementMonth { get; set; }          // e.g. "2024-11"
}

public enum JobStatus
{
    Queued,
    Processing,
    Complete,
    Failed
}

/// <summary>
/// Message body placed on SQS. Lightweight — the worker fetches the
/// full file from S3 rather than passing it through the queue.
/// </summary>
public class ProcessingJobMessage
{
    public string JobId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string UserEmail { get; set; } = string.Empty;
    public string S3Key { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public decimal MonthlyIncome { get; set; }
    public string? StatementMonth { get; set; }
    public DateTimeOffset EnqueuedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// API response returned immediately after upload (202 Accepted).
/// </summary>
public class UploadResponse
{
    public string JobId { get; set; } = string.Empty;
    public string Message { get; set; } = "Your statement is being analyzed. You will receive an email when complete.";
    public string StatusCheckUrl { get; set; } = string.Empty;
}

/// <summary>
/// Chat message for the conversational advisor.
/// </summary>
public class ChatMessage
{
    public string Role { get; set; } = string.Empty;   // "user" or "assistant"
    public string Content { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A conversation session stored in DynamoDB.
/// PK = UserId, SK = "SESSION#" + SessionId
/// </summary>
public class ChatSession
{
    public string UserId { get; set; } = string.Empty;
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
    public List<ChatMessage> Messages { get; set; } = [];
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastActivityAt { get; set; } = DateTimeOffset.UtcNow;
}
