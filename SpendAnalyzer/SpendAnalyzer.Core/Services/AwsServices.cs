using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SimpleEmail;
using Amazon.SimpleEmail.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using Microsoft.Extensions.Options;
using SpendAnalyzer.Core.Config;
using SpendAnalyzer.Core.Models;

namespace SpendAnalyzer.Core.Services;

// ─────────────────────────────────────────────────────────────────────────────
// S3 SERVICE
// ─────────────────────────────────────────────────────────────────────────────

public class S3Service(IAmazonS3 s3, IOptions<AwsOptions> opts)
{
    private readonly AwsOptions _opts = opts.Value;

    public async Task<string> UploadPdfAsync(
        string userId, string jobId, Stream fileStream, string fileName, CancellationToken ct = default)
    {
        // Key structure: {userId}/{yyyy-MM}/{jobId}/{fileName}
        // Makes it easy to list all statements for a user or clean up by month.
        var month = DateTime.UtcNow.ToString("yyyy-MM");
        var s3Key = $"{userId}/{month}/{jobId}/{fileName}";

        await s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _opts.S3BucketName,
            Key = s3Key,
            InputStream = fileStream,
            ContentType = "application/pdf",
            ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256,
            Metadata =
            {
                ["userId"] = userId,
                ["jobId"] = jobId,
                ["originalFileName"] = fileName
            }
        }, ct);

        return s3Key;
    }

    public async Task<byte[]> DownloadPdfAsync(string s3Key, CancellationToken ct = default)
    {
        var response = await s3.GetObjectAsync(new GetObjectRequest
        {
            BucketName = _opts.S3BucketName,
            Key = s3Key
        }, ct);

        using var ms = new MemoryStream();
        await response.ResponseStream.CopyToAsync(ms, ct);
        return ms.ToArray();
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// SQS SERVICE
// ─────────────────────────────────────────────────────────────────────────────

public class SqsService(IAmazonSQS sqs, IOptions<AwsOptions> opts)
{
    private readonly AwsOptions _opts = opts.Value;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task EnqueueJobAsync(ProcessingJobMessage job, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(job, JsonOpts);
        await sqs.SendMessageAsync(new SendMessageRequest
        {
            QueueUrl = _opts.SqsQueueUrl,
            MessageBody = body,
            // MessageGroupId not needed — using standard queue, not FIFO.
            // Add MessageDeduplicationId if switching to FIFO.
        }, ct);
    }

    public async Task<List<(ProcessingJobMessage Job, string ReceiptHandle)>> DequeueJobsAsync(
        CancellationToken ct = default)
    {
        var response = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
        {
            QueueUrl = _opts.SqsQueueUrl,
            MaxNumberOfMessages = _opts.SqsMaxMessages,
            WaitTimeSeconds = _opts.SqsLongPollWaitSeconds,       // long polling
            VisibilityTimeout = _opts.SqsVisibilityTimeoutSeconds, // hide from other workers
            MessageAttributeNames = ["All"]
        }, ct);

        var results = new List<(ProcessingJobMessage, string)>();
        foreach (var msg in response.Messages)
        {
            var job = JsonSerializer.Deserialize<ProcessingJobMessage>(msg.Body, JsonOpts);
            if (job != null) results.Add((job, msg.ReceiptHandle));
        }
        return results;
    }

    public async Task DeleteMessageAsync(string receiptHandle, CancellationToken ct = default)
    {
        await sqs.DeleteMessageAsync(_opts.SqsQueueUrl, receiptHandle, ct);
    }

    /// <summary>Extends visibility timeout to prevent re-delivery while still processing.</summary>
    public async Task ExtendVisibilityAsync(
        string receiptHandle, int additionalSeconds = 60, CancellationToken ct = default)
    {
        await sqs.ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest
        {
            QueueUrl = _opts.SqsQueueUrl,
            ReceiptHandle = receiptHandle,
            VisibilityTimeout = additionalSeconds
        }, ct);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// DYNAMODB SERVICE
// ─────────────────────────────────────────────────────────────────────────────

public class DynamoDbService(IAmazonDynamoDB dynamo, IOptions<AwsOptions> opts)
{
    private readonly AwsOptions _opts = opts.Value;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    // ---- ProcessingTransaction ----

    public async Task SaveTransactionAsync(ProcessingTransaction tx, CancellationToken ct = default)
    {
        // DynamoDB single-table design:
        // PK = "USER#{userId}", SK = "JOB#{jobId}"
        // GSI on Status for queue monitoring dashboard
        var item = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"USER#{tx.UserId}" },
            ["SK"] = new AttributeValue { S = $"JOB#{tx.JobId}" },
            ["EntityType"] = new AttributeValue { S = "Transaction" },
            ["JobId"] = new AttributeValue { S = tx.JobId },
            ["UserId"] = new AttributeValue { S = tx.UserId },
            ["FileName"] = new AttributeValue { S = tx.FileName },
            ["FileType"] = new AttributeValue { S = tx.FileType },
            ["FileSizeBytes"] = new AttributeValue { N = tx.FileSizeBytes.ToString() },
            ["S3Key"] = new AttributeValue { S = tx.S3Key },
            ["Status"] = new AttributeValue { S = tx.Status.ToString() },
            ["TransactionTime"] = new AttributeValue { S = tx.TransactionTime.ToString("O") },
            ["MonthlyIncomeAtUpload"] = new AttributeValue { N = tx.MonthlyIncomeAtUpload.ToString() },
        };

        if (tx.CompletedAt.HasValue)
            item["CompletedAt"] = new AttributeValue { S = tx.CompletedAt.Value.ToString("O") };
        if (!string.IsNullOrEmpty(tx.SpendSummary))
            item["SpendSummary"] = new AttributeValue { S = tx.SpendSummary };
        if (!string.IsNullOrEmpty(tx.FinancialStrengthSummary))
            item["FinancialStrengthSummary"] = new AttributeValue { S = tx.FinancialStrengthSummary };
        if (tx.OverallHealthScore.HasValue)
            item["OverallHealthScore"] = new AttributeValue { N = tx.OverallHealthScore.Value.ToString() };
        if (!string.IsNullOrEmpty(tx.FailureReason))
            item["FailureReason"] = new AttributeValue { S = tx.FailureReason };
        if (!string.IsNullOrEmpty(tx.StatementMonth))
            item["StatementMonth"] = new AttributeValue { S = tx.StatementMonth };

        await dynamo.PutItemAsync(new PutItemRequest
        {
            TableName = _opts.DynamoDbTableName,
            Item = item
        }, ct);
    }

    public async Task<ProcessingTransaction?> GetTransactionAsync(
        string userId, string jobId, CancellationToken ct = default)
    {
        var response = await dynamo.GetItemAsync(new GetItemRequest
        {
            TableName = _opts.DynamoDbTableName,
            Key = new Dictionary<string, AttributeValue>
            {
                ["PK"] = new AttributeValue { S = $"USER#{userId}" },
                ["SK"] = new AttributeValue { S = $"JOB#{jobId}" }
            }
        }, ct);

        if (!response.IsItemSet) return null;
        return MapToTransaction(response.Item);
    }

    public async Task<List<ProcessingTransaction>> GetUserTransactionsAsync(
        string userId, CancellationToken ct = default)
    {
        var response = await dynamo.QueryAsync(new QueryRequest
        {
            TableName = _opts.DynamoDbTableName,
            KeyConditionExpression = "PK = :pk AND begins_with(SK, :prefix)",
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                [":pk"] = new AttributeValue { S = $"USER#{userId}" },
                [":prefix"] = new AttributeValue { S = "JOB#" }
            },
            ScanIndexForward = false, // newest first
            Limit = 20
        }, ct);

        return response.Items.Select(MapToTransaction).ToList();
    }

    // ---- FinancialProfile ----

    public async Task SaveProfileAsync(FinancialProfile profile, CancellationToken ct = default)
    {
        var profileJson = JsonSerializer.Serialize(profile, JsonOpts);
        await dynamo.PutItemAsync(new PutItemRequest
        {
            TableName = _opts.DynamoDbTableName,
            Item = new Dictionary<string, AttributeValue>
            {
                ["PK"] = new AttributeValue { S = $"USER#{profile.UserId}" },
                ["SK"] = new AttributeValue { S = "PROFILE" },
                ["EntityType"] = new AttributeValue { S = "FinancialProfile" },
                ["ProfileData"] = new AttributeValue { S = profileJson },
                ["LastUpdated"] = new AttributeValue { S = profile.LastUpdated.ToString("O") }
            }
        }, ct);
    }

    public async Task<FinancialProfile?> GetProfileAsync(string userId, CancellationToken ct = default)
    {
        var response = await dynamo.GetItemAsync(new GetItemRequest
        {
            TableName = _opts.DynamoDbTableName,
            Key = new Dictionary<string, AttributeValue>
            {
                ["PK"] = new AttributeValue { S = $"USER#{userId}" },
                ["SK"] = new AttributeValue { S = "PROFILE" }
            }
        }, ct);

        if (!response.IsItemSet) return null;
        var json = response.Item["ProfileData"].S;
        return JsonSerializer.Deserialize<FinancialProfile>(json, JsonOpts);
    }

    // ---- ChatSession ----

    public async Task SaveChatSessionAsync(ChatSession session, CancellationToken ct = default)
    {
        var messagesJson = JsonSerializer.Serialize(session.Messages, JsonOpts);
        await dynamo.PutItemAsync(new PutItemRequest
        {
            TableName = _opts.DynamoDbTableName,
            Item = new Dictionary<string, AttributeValue>
            {
                ["PK"] = new AttributeValue { S = $"USER#{session.UserId}" },
                ["SK"] = new AttributeValue { S = $"SESSION#{session.SessionId}" },
                ["EntityType"] = new AttributeValue { S = "ChatSession" },
                ["SessionId"] = new AttributeValue { S = session.SessionId },
                ["Messages"] = new AttributeValue { S = messagesJson },
                ["LastActivityAt"] = new AttributeValue { S = session.LastActivityAt.ToString("O") },
                // TTL: expire sessions after 90 days (DynamoDB TTL attribute)
                ["TTL"] = new AttributeValue { N = DateTimeOffset.UtcNow.AddDays(90).ToUnixTimeSeconds().ToString() }
            }
        }, ct);
    }

    public async Task<ChatSession?> GetChatSessionAsync(
        string userId, string sessionId, CancellationToken ct = default)
    {
        var response = await dynamo.GetItemAsync(new GetItemRequest
        {
            TableName = _opts.DynamoDbTableName,
            Key = new Dictionary<string, AttributeValue>
            {
                ["PK"] = new AttributeValue { S = $"USER#{userId}" },
                ["SK"] = new AttributeValue { S = $"SESSION#{sessionId}" }
            }
        }, ct);

        if (!response.IsItemSet) return null;

        var messagesJson = response.Item["Messages"].S;
        return new ChatSession
        {
            UserId = userId,
            SessionId = sessionId,
            Messages = JsonSerializer.Deserialize<List<ChatMessage>>(messagesJson, JsonOpts) ?? [],
            LastActivityAt = DateTimeOffset.Parse(response.Item["LastActivityAt"].S)
        };
    }

    private static ProcessingTransaction MapToTransaction(Dictionary<string, AttributeValue> item) =>
        new()
        {
            UserId = item["UserId"].S,
            JobId = item["JobId"].S,
            FileName = item["FileName"].S,
            FileType = item["FileType"].S,
            FileSizeBytes = long.Parse(item["FileSizeBytes"].N),
            S3Key = item["S3Key"].S,
            Status = Enum.Parse<JobStatus>(item["Status"].S),
            TransactionTime = DateTimeOffset.Parse(item["TransactionTime"].S),
            MonthlyIncomeAtUpload = decimal.Parse(item["MonthlyIncomeAtUpload"].N),
            SpendSummary = item.TryGetValue("SpendSummary", out var s) ? s.S : null,
            FinancialStrengthSummary = item.TryGetValue("FinancialStrengthSummary", out var f) ? f.S : null,
            OverallHealthScore = item.TryGetValue("OverallHealthScore", out var h) ? int.Parse(h.N) : null,
            FailureReason = item.TryGetValue("FailureReason", out var fr) ? fr.S : null,
            StatementMonth = item.TryGetValue("StatementMonth", out var sm) ? sm.S : null,
        };
}

// ─────────────────────────────────────────────────────────────────────────────
// SES SERVICE
// ─────────────────────────────────────────────────────────────────────────────

public class SesService(IAmazonSimpleEmailService ses, IOptions<AwsOptions> opts)
{
    private readonly AwsOptions _opts = opts.Value;

    public async Task SendAnalysisSummaryAsync(
        string toEmail,
        string userName,
        ProcessingTransaction tx,
        string apiBaseUrl,
        CancellationToken ct = default)
    {
        var subject = $"Your SpendAnalyzer report is ready — {tx.StatementMonth ?? "Latest statement"}";
        var htmlBody = BuildEmailHtml(userName, tx, apiBaseUrl);
        var textBody = BuildEmailText(userName, tx, apiBaseUrl);

        await ses.SendEmailAsync(new SendEmailRequest
        {
            Source = $"{_opts.SesFromName} <{_opts.SesFromEmail}>",
            Destination = new Destination { ToAddresses = [toEmail] },
            Message = new Amazon.SimpleEmail.Model.Message
            {
                Subject = new Content(subject),
                Body = new Body
                {
                    Html = new Content(htmlBody),
                    Text = new Content(textBody)
                }
            }
        }, ct);
    }

    private static string BuildEmailHtml(string name, ProcessingTransaction tx, string apiBaseUrl) => $"""
        <!DOCTYPE html>
        <html>
        <body style="font-family: sans-serif; max-width: 600px; margin: auto; color: #333;">
          <h2 style="color: #1a56db;">Your financial analysis is ready</h2>
          <p>Hi {name},</p>
          <p>We've finished analyzing your credit card statement. Here's the summary:</p>

          {(tx.OverallHealthScore.HasValue ? $"""
          <div style="background: #f0f4ff; border-radius: 8px; padding: 16px; margin: 16px 0;">
            <strong>Financial Health Score: {tx.OverallHealthScore}/100</strong>
          </div>
          """ : "")}

          <h3>Spend Analysis</h3>
          <div style="background: #f9f9f9; border-radius: 8px; padding: 16px; white-space: pre-wrap; font-size: 14px;">
            {System.Web.HttpUtility.HtmlEncode(tx.SpendSummary?.Substring(0, Math.Min(tx.SpendSummary?.Length ?? 0, 1200)) ?? "Processing...")}
            {((tx.SpendSummary?.Length ?? 0) > 1200 ? "..." : "")}
          </div>

          <p style="margin-top: 24px;">
            <a href="{apiBaseUrl}/history" style="background: #1a56db; color: white; padding: 10px 20px; border-radius: 6px; text-decoration: none;">
              View full report
            </a>
          </p>

          <p style="color: #888; font-size: 12px; margin-top: 32px;">
            SpendAdvisor is an AI tool, not a licensed financial advisor.
            Recommendations are for informational purposes only.
          </p>
        </body>
        </html>
        """;

    private static string BuildEmailText(string name, ProcessingTransaction tx, string apiBaseUrl) => $"""
        Hi {name},

        Your SpendAnalyzer report for {tx.StatementMonth ?? "your latest statement"} is ready.

        {(tx.OverallHealthScore.HasValue ? $"Financial Health Score: {tx.OverallHealthScore}/100\n" : "")}

        SPEND ANALYSIS SUMMARY
        ──────────────────────
        {tx.SpendSummary?.Substring(0, Math.Min(tx.SpendSummary?.Length ?? 0, 800)) ?? ""}

        View your full report: {apiBaseUrl}/history

        ──────────────────────
        SpendAdvisor is an AI tool, not a licensed financial advisor.
        """;
}
