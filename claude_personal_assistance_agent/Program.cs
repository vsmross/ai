using TaskAgent.Services;

Console.WriteLine("╔════════════════════════════════════╗");
Console.WriteLine("║     Claude Task Automation Agent   ║");
Console.WriteLine("╚════════════════════════════════════╝");
Console.WriteLine("Commands: 'exit' to quit, 'clear' to reset memory\n");

var apiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")
    ?? throw new InvalidOperationException("Set ANTHROPIC_API_KEY environment variable.");

var agent = new TaskAgentService(apiKey);

while (true)
{
    Console.Write("\nYou: ");
    var input = Console.ReadLine()?.Trim();

    if (string.IsNullOrEmpty(input)) continue;
    if (input.Equals("exit", StringComparison.OrdinalIgnoreCase)) break;
    if (input.Equals("clear", StringComparison.OrdinalIgnoreCase))
    {
        agent.ClearHistory();
        Console.WriteLine("[Memory cleared]");
        continue;
    }

    Console.Write("\nAgent: ");
    await agent.ChatAsync(input);
    Console.WriteLine();
}
