using Microsoft.AspNetCore.Mvc;
using SpendAnalyzer.Core.Models;
using SpendAnalyzer.Core.Services;

namespace SpendAnalyzer.Api.Controllers;

// ─────────────────────────────────────────────────────────────────────────────
// CHAT CONTROLLER — conversational financial advisor
// ─────────────────────────────────────────────────────────────────────────────

[ApiController]
[Route("api/[controller]")]
public class ChatController(
    DynamoDbService dynamo,
    ClaudeService claude,
    ILogger<ChatController> logger) : ControllerBase
{
    /// <summary>
    /// Start a new chat session. Returns a sessionId to use for subsequent turns.
    /// </summary>
    [HttpPost("{userId}/sessions")]
    [ProducesResponseType(typeof(ChatSession), StatusCodes.Status201Created)]
    public async Task<IActionResult> StartSession(string userId, CancellationToken ct)
    {
        var session = new ChatSession { UserId = userId };
        await dynamo.SaveChatSessionAsync(session, ct);
        return CreatedAtAction(nameof(GetSession),
            new { userId, sessionId = session.SessionId }, session);
    }

    /// <summary>
    /// Send a message to the advisor. Returns Claude's response.
    /// The full conversation history is maintained server-side.
    /// </summary>
    [HttpPost("{userId}/sessions/{sessionId}/messages")]
    [ProducesResponseType(typeof(ChatTurnResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SendMessage(
        string userId, string sessionId,
        [FromBody] ChatTurnRequest request,
        CancellationToken ct)
    {
        // Load session and profile in parallel
        var sessionTask = dynamo.GetChatSessionAsync(userId, sessionId, ct);
        var profileTask = dynamo.GetProfileAsync(userId, ct);
        var transactionsTask = dynamo.GetUserTransactionsAsync(userId, ct);
        await Task.WhenAll(sessionTask, profileTask, transactionsTask);

        var session = await sessionTask;
        if (session is null)
            return NotFound(new { error = "Session not found." });

        var profile = await profileTask;
        var transactions = await transactionsTask;

        // Build profile context for Claude — use profile if exists, else basic income info
        var profileContext = profile?.ToAdvisorContext()
            ?? $"User has no detailed profile yet. Monthly income context from uploads: " +
               $"{transactions.FirstOrDefault()?.MonthlyIncomeAtUpload:C0}/month";

        // Most recent completed analysis for context
        var recentSummary = transactions
            .FirstOrDefault(t => t.Status == JobStatus.Complete)?.SpendSummary
            ?? "No statement analysis available yet.";

        logger.LogInformation("Chat turn: userId={UserId}, sessionId={SessionId}", userId, sessionId);

        // Call Claude with full conversation history
        var response = await claude.ChatAsync(
            profileContext, recentSummary, session.Messages, request.Message, ct);

        // Append both turns to session history and persist
        session.Messages.Add(new ChatMessage { Role = "user", Content = request.Message });
        session.Messages.Add(new ChatMessage { Role = "assistant", Content = response });
        session.LastActivityAt = DateTimeOffset.UtcNow;
        await dynamo.SaveChatSessionAsync(session, ct);

        return Ok(new ChatTurnResponse
        {
            SessionId = sessionId,
            UserMessage = request.Message,
            AdvisorResponse = response,
            TurnNumber = session.Messages.Count / 2
        });
    }

    /// <summary>Get a session with its full message history.</summary>
    [HttpGet("{userId}/sessions/{sessionId}")]
    [ProducesResponseType(typeof(ChatSession), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSession(
        string userId, string sessionId, CancellationToken ct)
    {
        var session = await dynamo.GetChatSessionAsync(userId, sessionId, ct);
        if (session is null) return NotFound();
        return Ok(session);
    }
}

public class ChatTurnRequest
{
    public string Message { get; set; } = string.Empty;
}

public class ChatTurnResponse
{
    public string SessionId { get; set; } = string.Empty;
    public string UserMessage { get; set; } = string.Empty;
    public string AdvisorResponse { get; set; } = string.Empty;
    public int TurnNumber { get; set; }
}

// ─────────────────────────────────────────────────────────────────────────────
// JOBS CONTROLLER — status checks for async processing
// ─────────────────────────────────────────────────────────────────────────────

[ApiController]
[Route("api/[controller]")]
public class JobsController(DynamoDbService dynamo) : ControllerBase
{
    /// <summary>Check the status of a processing job.</summary>
    [HttpGet("{jobId}/status")]
    [ProducesResponseType(typeof(JobStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetStatus(
        string jobId, [FromQuery] string userId, CancellationToken ct)
    {
        var tx = await dynamo.GetTransactionAsync(userId, jobId, ct);
        if (tx is null) return NotFound(new { error = "Job not found." });

        return Ok(new JobStatusResponse
        {
            JobId = tx.JobId,
            Status = tx.Status.ToString(),
            FileName = tx.FileName,
            TransactionTime = tx.TransactionTime,
            CompletedAt = tx.CompletedAt,
            OverallHealthScore = tx.OverallHealthScore,
            // Only include summary if complete
            Summary = tx.Status == JobStatus.Complete ? tx.SpendSummary : null,
            FailureReason = tx.Status == JobStatus.Failed ? tx.FailureReason : null
        });
    }

    /// <summary>Get all processing history for a user.</summary>
    [HttpGet("user/{userId}")]
    [ProducesResponseType(typeof(List<JobStatusResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUserHistory(string userId, CancellationToken ct)
    {
        var transactions = await dynamo.GetUserTransactionsAsync(userId, ct);
        var responses = transactions.Select(tx => new JobStatusResponse
        {
            JobId = tx.JobId,
            Status = tx.Status.ToString(),
            FileName = tx.FileName,
            TransactionTime = tx.TransactionTime,
            CompletedAt = tx.CompletedAt,
            OverallHealthScore = tx.OverallHealthScore,
            Summary = tx.Status == JobStatus.Complete ? tx.SpendSummary : null
        }).ToList();

        return Ok(responses);
    }
}

public class JobStatusResponse
{
    public string JobId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public DateTimeOffset TransactionTime { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int? OverallHealthScore { get; set; }
    public string? Summary { get; set; }
    public string? FailureReason { get; set; }
}
