namespace TaskAgent.Services;

public static class ToolDefinitions
{
    public static object[] All =>
    [
        new
        {
            name = "add_task",
            description = "Add a new to-do task.",
            input_schema = new
            {
                type = "object",
                properties = new
                {
                    title       = new { type = "string", description = "Task title" },
                    description = new { type = "string", description = "Optional details" },
                    priority    = new { type = "string", @enum = new[] { "low", "medium", "high" }, description = "Priority level" },
                    due_date    = new { type = "string", description = "ISO 8601 due date/time, e.g. 2025-09-01T09:00:00" }
                },
                required = new[] { "title" }
            }
        },
        new
        {
            name = "get_tasks",
            description = "List tasks, optionally filtered by status or priority.",
            input_schema = new
            {
                type = "object",
                properties = new
                {
                    status   = new { type = "string", @enum = new[] { "pending", "done" } },
                    priority = new { type = "string", @enum = new[] { "low", "medium", "high" } }
                }
            }
        },
        new
        {
            name = "complete_task",
            description = "Mark a task as completed.",
            input_schema = new
            {
                type = "object",
                properties = new
                {
                    task_id = new { type = "string", description = "The task ID to mark done" }
                },
                required = new[] { "task_id" }
            }
        },
        new
        {
            name = "add_reminder",
            description = "Set a reminder with a message at a specific time.",
            input_schema = new
            {
                type = "object",
                properties = new
                {
                    message   = new { type = "string", description = "Reminder message" },
                    remind_at = new { type = "string", description = "ISO 8601 date/time for the reminder" }
                },
                required = new[] { "message" }
            }
        },
        new
        {
            name = "get_reminders",
            description = "List all reminders.",
            input_schema = new { type = "object", properties = new { } }
        },
        new
        {
            name = "schedule_event",
            description = "Schedule a calendar event.",
            input_schema = new
            {
                type = "object",
                properties = new
                {
                    title    = new { type = "string", description = "Event title" },
                    start    = new { type = "string", description = "ISO 8601 start date/time" },
                    end      = new { type = "string", description = "ISO 8601 end date/time (defaults to 1 hour after start)" },
                    location = new { type = "string", description = "Optional location" }
                },
                required = new[] { "title", "start" }
            }
        },
        new
        {
            name = "get_events",
            description = "List calendar events, optionally filtered by date.",
            input_schema = new
            {
                type = "object",
                properties = new
                {
                    date = new { type = "string", description = "Filter by date (YYYY-MM-DD)" }
                }
            }
        }
    ];
}
