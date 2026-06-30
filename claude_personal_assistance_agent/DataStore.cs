using TaskAgent.Models;

namespace TaskAgent.Services;

/// <summary>In-memory store — swap for EF Core / SQLite for persistence.</summary>
public class DataStore
{
    public List<TaskItem> Tasks { get; } = [];
    public List<Reminder> Reminders { get; } = [];
    public List<CalendarEvent> Events { get; } = [];
}
