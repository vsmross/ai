using System.Text.Json;
using TaskAgent.Models;

namespace TaskAgent.Services;

public class ToolExecutor(DataStore store)
{
    public string Execute(string toolName, JsonElement input)
    {
        return toolName switch
        {
            "add_task"       => AddTask(input),
            "get_tasks"      => GetTasks(input),
            "complete_task"  => CompleteTask(input),
            "add_reminder"   => AddReminder(input),
            "get_reminders"  => GetReminders(),
            "schedule_event" => ScheduleEvent(input),
            "get_events"     => GetEvents(input),
            _                => $"Unknown tool: {toolName}"
        };
    }

    private string AddTask(JsonElement input)
    {
        var task = new TaskItem
        {
            Title       = GetString(input, "title") ?? "Untitled task",
            Description = GetString(input, "description"),
            Priority    = GetString(input, "priority") ?? "medium",
        };

        if (input.TryGetProperty("due_date", out var due) &&
            DateTime.TryParse(due.GetString(), out var dt))
            task.DueDate = dt;

        store.Tasks.Add(task);
        return $"Task added: {task}";
    }

    private string GetTasks(JsonElement input)
    {
        var items = store.Tasks.AsEnumerable();

        if (input.TryGetProperty("status", out var s) && s.GetString() is { } status)
            items = items.Where(t => t.Status.Equals(status, StringComparison.OrdinalIgnoreCase));

        if (input.TryGetProperty("priority", out var p) && p.GetString() is { } priority)
            items = items.Where(t => t.Priority.Equals(priority, StringComparison.OrdinalIgnoreCase));

        var list = items.ToList();
        if (list.Count == 0) return "No tasks found.";
        return string.Join("\n", list.Select(t => t.ToString()));
    }

    private string CompleteTask(JsonElement input)
    {
        var id = GetString(input, "task_id");
        var task = store.Tasks.FirstOrDefault(t => t.Id == id);
        if (task is null) return $"Task '{id}' not found.";
        task.Status = "done";
        return $"Marked done: {task}";
    }

    private string AddReminder(JsonElement input)
    {
        var reminder = new Reminder
        {
            Message = GetString(input, "message") ?? "Reminder"
        };

        if (input.TryGetProperty("remind_at", out var at) &&
            DateTime.TryParse(at.GetString(), out var dt))
            reminder.RemindAt = dt;
        else
            reminder.RemindAt = DateTime.Now.AddHours(1);

        store.Reminders.Add(reminder);
        return $"Reminder set: {reminder}";
    }

    private string GetReminders()
    {
        if (store.Reminders.Count == 0) return "No reminders.";
        return string.Join("\n", store.Reminders.Select(r => r.ToString()));
    }

    private string ScheduleEvent(JsonElement input)
    {
        var ev = new CalendarEvent
        {
            Title    = GetString(input, "title") ?? "Untitled event",
            Location = GetString(input, "location"),
        };

        if (input.TryGetProperty("start", out var s) && DateTime.TryParse(s.GetString(), out var start))
            ev.Start = start;

        if (input.TryGetProperty("end", out var e) && DateTime.TryParse(e.GetString(), out var end))
            ev.End = end;
        else
            ev.End = ev.Start.AddHours(1);

        store.Events.Add(ev);
        return $"Event scheduled: {ev}";
    }

    private string GetEvents(JsonElement input)
    {
        var items = store.Events.AsEnumerable();

        if (input.TryGetProperty("date", out var d) && DateTime.TryParse(d.GetString(), out var date))
            items = items.Where(e => e.Start.Date == date.Date);

        var list = items.OrderBy(e => e.Start).ToList();
        if (list.Count == 0) return "No events found.";
        return string.Join("\n", list.Select(e => e.ToString()));
    }

    private static string? GetString(JsonElement el, string key) =>
        el.TryGetProperty(key, out var v) ? v.GetString() : null;
}
