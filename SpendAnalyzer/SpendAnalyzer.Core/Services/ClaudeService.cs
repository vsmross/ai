using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using SpendAnalyzer.Core.Config;
using SpendAnalyzer.Core.Models;
using SpendAnalyzer.Core.Prompts;

namespace SpendAnalyzer.Core.Services;

public class ClaudeService(HttpClient httpClient, IOptions<AnthropicOptions> options)
{
    private readonly AnthropicOptions _options = options.Value;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    /// <summary>
    /// Analyzes a credit card PDF statement. Sends the PDF as a native document
    /// block — Claude reads it directly, no text extraction needed.
    /// </summary>
    public async Task<string> AnalyzePdfAsync(
        byte[] pdfBytes,
        decimal monthlyIncome,
        string? profileContext = null,
        CancellationToken ct = default)
    {
        var prompt = AdvisorPrompts.BuildPdfAnalysisPrompt(monthlyIncome, profileContext);
        var base64Pdf = Convert.ToBase64String(pdfBytes);

        var requestBody = new
        {
            model = _options.Model,
            max_tokens = _options.MaxTokens,
            system = AdvisorPrompts.SystemPrompt,
            messages = new[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        // Native PDF document block — Claude reads structure, not just text
                        new
                        {
                            type = "document",
                            source = new
                            {
                                type = "base64",
                                media_type = "application/pdf",
                                data = base64Pdf
                            }
                        },
                        // Text prompt follows the document
                        new
                        {
                            type = "text",
                            text = prompt
                        }
                    }
                }
            }
        };

        return await CallApiAsync(requestBody, ct);
    }

    /// <summary>
    /// Generates a financial strength assessment from computed metrics and profile.
    /// </summary>
    public async Task<string> AssessFinancialStrengthAsync(
        string profileContext,
        string metricsJson,
        CancellationToken ct = default)
    {
        var prompt = AdvisorPrompts.BuildStrengthAssessmentPrompt(profileContext, metricsJson);

        var requestBody = new
        {
            model = _options.Model,
            max_tokens = _options.MaxTokens,
            system = AdvisorPrompts.SystemPrompt,
            messages = new[]
            {
                new { role = "user", content = prompt }
            }
        };

        return await CallApiAsync(requestBody, ct);
    }

    /// <summary>
    /// Conversational advisor turn. Accepts full message history for multi-turn memory.
    /// The system prompt embeds the financial profile so every turn is context-aware.
    /// </summary>
    public async Task<string> ChatAsync(
        string profileContext,
        string recentStatementSummary,
        List<ChatMessage> messageHistory,
        string newUserMessage,
        CancellationToken ct = default)
    {
        var systemPrompt = AdvisorPrompts.BuildChatSystemPrompt(profileContext, recentStatementSummary);

        // Build message array from history + new message
        var messages = messageHistory
            .Select(m => new { role = m.Role, content = m.Content })
            .Append(new { role = "user", content = newUserMessage })
            .ToArray();

        var requestBody = new
        {
            model = _options.Model,
            max_tokens = _options.MaxTokens,
            system = systemPrompt,
            messages
        };

        return await CallApiAsync(requestBody, ct);
    }

    private async Task<string> CallApiAsync(object requestBody, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(requestBody, JsonOpts);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/messages");
        request.Headers.Add("x-api-key", _options.ApiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await httpClient.SendAsync(request, ct);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException(
                $"Anthropic API error {response.StatusCode}: {error}");
        }

        var responseJson = await response.Content.ReadAsStringAsync(ct);
        var doc = JsonNode.Parse(responseJson);

        // Extract text from first content block
        return doc?["content"]?[0]?["text"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Unexpected response shape from Anthropic API.");
    }
}
