using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace TaskAgent.Services;

public class TaskAgentService
{
    private static readonly string SystemPrompt = $"""
        You are a helpful task automation assistant. Today is {DateTime.Now:dddd, MMMM d, yyyy}.

        You help users manage their to-do list, reminders, and calendar events.
        - Always confirm actions clearly after executing a tool.
        - When listing items, format them neatly.
        - If a user says something vague like "remind me tomorrow", infer a reasonable time (e.g. 9:00 AM).
        - Be proactive: if someone adds many tasks, offer to prioritize or schedule them.
        """;

    private readonly HttpClient _http;
    private readonly DataStore _store = new();
    private readonly ToolExecutor _executor;
    private readonly List<object> _history = [];
    private const string Model = "claude-sonnet-4-6";
    private const int MaxRetries = 3;

    public TaskAgentService(string apiKey)
    {
        _executor = new ToolExecutor(_store);
        _http = new HttpClient();
        _http.DefaultRequestHeaders.Add("x-api-key", apiKey);
        _http.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
    }

    public void ClearHistory() => _history.Clear();

    public async Task ChatAsync(string userMessage)
    {
        _history.Add(new { role = "user", content = userMessage });

        // Agentic loop: keep going until Claude stops using tools
        for (int iteration = 0; iteration < 10; iteration++)
        {
            var (stopReason, assistantContent) = await StreamResponseAsync();

            // Add Claude's full response to history
            _history.Add(new { role = "assistant", content = assistantContent });

            if (stopReason != "tool_use") break;

            // Execute all tool calls and feed results back
            var toolResults = new List<object>();
            foreach (var block in assistantContent.OfType<JsonElement>())
            {
                if (block.TryGetProperty("type", out var t) && t.GetString() == "tool_use")
                {
                    var toolId   = block.GetProperty("id").GetString()!;
                    var toolName = block.GetProperty("name").GetString()!;
                    var toolInput = block.GetProperty("input");

                    Console.WriteLine(); // newline after streamed text
                    Console.ForegroundColor = ConsoleColor.DarkGray;
                    Console.Write($"  [calling {toolName}...] ");
                    Console.ResetColor();

                    var result = _executor.Execute(toolName, toolInput);
                    toolResults.Add(new
                    {
                        type        = "tool_result",
                        tool_use_id = toolId,
                        content     = result
                    });
                }
            }

            if (toolResults.Count == 0) break;
            _history.Add(new { role = "user", content = toolResults });
        }
    }

    private async Task<(string stopReason, List<object> content)> StreamResponseAsync()
    {
        var payload = new
        {
            model      = Model,
            max_tokens = 1024,
            system     = SystemPrompt,
            tools      = ToolDefinitions.All,
            stream     = true,
            messages   = _history
        };

        var json    = JsonSerializer.Serialize(payload);
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        for (int attempt = 1; attempt <= MaxRetries; attempt++)
        {
            try
            {
                using var response = await _http.PostAsync(
                    "https://api.anthropic.com/v1/messages", content);
                response.EnsureSuccessStatusCode();

                return await ParseStreamAsync(response);
            }
            catch (HttpRequestException ex) when (attempt < MaxRetries)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"\n  [Retry {attempt}/{MaxRetries}: {ex.Message}]");
                Console.ResetColor();
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)));
            }
        }

        throw new Exception("All retries exhausted.");
    }

    private async Task<(string stopReason, List<object> contentBlocks)> ParseStreamAsync(
        HttpResponseMessage response)
    {
        using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);

        var contentBlocks = new List<object>();
        var currentText   = new StringBuilder();
        string? stopReason = null;

        // State for building tool_use blocks
        string? currentToolId   = null;
        string? currentToolName = null;
        var     currentToolJson = new StringBuilder();
        int     currentIndex    = -1;

        string? line;
        while ((line = await reader.ReadLineAsync()) != null)
        {
            if (!line.StartsWith("data: ")) continue;
            var data = line[6..];
            if (data == "[DONE]") break;

            JsonElement evt;
            try { evt = JsonSerializer.Deserialize<JsonElement>(data); }
            catch { continue; }

            var evtType = evt.TryGetProperty("type", out var ty) ? ty.GetString() : null;

            switch (evtType)
            {
                case "content_block_start":
                    var block = evt.GetProperty("content_block");
                    currentIndex = evt.GetProperty("index").GetInt32();

                    if (block.GetProperty("type").GetString() == "tool_use")
                    {
                        currentToolId   = block.GetProperty("id").GetString();
                        currentToolName = block.GetProperty("name").GetString();
                        currentToolJson.Clear();
                    }
                    break;

                case "content_block_delta":
                    var delta = evt.GetProperty("delta");
                    var deltaType = delta.GetProperty("type").GetString();

                    if (deltaType == "text_delta")
                    {
                        var text = delta.GetProperty("text").GetString() ?? "";
                        Console.Write(text);
                        currentText.Append(text);
                    }
                    else if (deltaType == "input_json_delta")
                    {
                        currentToolJson.Append(delta.GetProperty("partial_json").GetString());
                    }
                    break;

                case "content_block_stop":
                    if (currentToolName != null)
                    {
                        // Reconstruct a tool_use JsonElement for history
                        var toolJson = $$$"""
                            {
                              "type": "tool_use",
                              "id": "{{{currentToolId}}}",
                              "name": "{{{currentToolName}}}",
                              "input": {{{(currentToolJson.Length > 0 ? currentToolJson.ToString() : "{}")}}}
                            }
                            """;
                        contentBlocks.Add(JsonSerializer.Deserialize<JsonElement>(toolJson));
                        currentToolName = null;
                        currentToolId   = null;
                        currentToolJson.Clear();
                    }
                    else if (currentText.Length > 0)
                    {
                        contentBlocks.Add(new { type = "text", text = currentText.ToString() });
                        currentText.Clear();
                    }
                    break;

                case "message_delta":
                    if (evt.TryGetProperty("delta", out var msgDelta) &&
                        msgDelta.TryGetProperty("stop_reason", out var sr))
                        stopReason = sr.GetString();
                    break;
            }
        }

        return (stopReason ?? "end_turn", contentBlocks);
    }
}
