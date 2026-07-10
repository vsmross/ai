namespace SpendAnalyzer.Core.Config;

public class AwsOptions
{
    public string Region { get; set; } = "us-east-1";
    public string S3BucketName { get; set; } = string.Empty;
    public string SqsQueueUrl { get; set; } = string.Empty;
    public string SqsDeadLetterQueueUrl { get; set; } = string.Empty;
    public string DynamoDbTableName { get; set; } = "SpendAnalyzer";
    public string SesFromEmail { get; set; } = string.Empty;
    public string SesFromName { get; set; } = "SpendAnalyzer";

    // SQS polling config
    public int SqsLongPollWaitSeconds { get; set; } = 20;
    public int SqsMaxMessages { get; set; } = 5;
    public int SqsVisibilityTimeoutSeconds { get; set; } = 300; // 5 min - enough for Claude call
    public int SqsMaxRetries { get; set; } = 3;
}

public class AnthropicOptions
{
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "claude-sonnet-4-6";
    public int MaxTokens { get; set; } = 4096;
    public string BaseUrl { get; set; } = "https://api.anthropic.com";
}

public class AppOptions
{
    public string ApiBaseUrl { get; set; } = string.Empty;     // for status check URLs in email
    public int MaxFileSizeMb { get; set; } = 10;
    public string[] AllowedFileTypes { get; set; } = ["application/pdf"];
}
