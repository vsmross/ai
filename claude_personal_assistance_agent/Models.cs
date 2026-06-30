namespace TaskAgent.Models;

public class TaskItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Priority { get; set; } = "medium"; // low | medium | high
    public string Status { get; set; } = "pending";  // pending | done
    public DateTime? DueDate { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public override string ToString() =>
        $"[{Id}] {Title} | Priority: {Priority} | Status: {Status}" +
        (DueDate.HasValue ? $" | Due: {DueDate:yyyy-MM-dd HH:mm}" : "");
}

public class Reminder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Message { get; set; } = string.Empty;
    public DateTime RemindAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public override string ToString() =>
        $"[{Id}] \"{Message}\" at {RemindAt:yyyy-MM-dd HH:mm}";
}

public class CalendarEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = string.Empty;
    public string? Location { get; set; }
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public override string ToString() =>
        $"[{Id}] {Title} | {Start:yyyy-MM-dd HH:mm} → {End:HH:mm}" +
        (Location != null ? $" @ {Location}" : "");
}
