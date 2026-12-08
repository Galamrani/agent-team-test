namespace AgentTeam.Core.Domain;

// The board's words. Status names are written as in tasks.json: "in_progress", "pr_open".
public enum TaskState { Todo, Planning, Planned, InProgress, Review, Approved, PrOpen, Blocked }

public enum SubtaskState { Todo, Dev, Qa, Merged, Blocked }

/// <summary>One task as the board holds it. The core reads its text once, at the start of a run.</summary>
public sealed record TaskItem(
    string Id,
    string Title,
    string? Description,
    IReadOnlyList<string> Acceptance,
    int? Priority,
    TaskState Status,
    IReadOnlyList<SubtaskView> Subtasks,
    string? Branch,
    string? PullRequest);

/// <summary>A subtask as people see it on the board.</summary>
public sealed record SubtaskView(string Id, string Title, IReadOnlyList<string> DependsOn, SubtaskState Status);

/// <summary>What the core writes to the board: a copy of the run's progress.</summary>
public sealed record TaskProgress(TaskState Status, string? Branch, string? PullRequest, IReadOnlyList<SubtaskView> Subtasks)
{
    /// <summary>A task set back to the start (<c>team clean --reset</c>).</summary>
    public static TaskProgress Reset { get; } = new(TaskState.Todo, null, null, []);
}

public sealed record NewTask(string Title, string? Description);

/// <summary>The words a status is written as.</summary>
public static class StateWords
{
    public static string Of(TaskState state) => state switch
    {
        TaskState.Todo => "todo",
        TaskState.Planning => "planning",
        TaskState.Planned => "planned",
        TaskState.InProgress => "in_progress",
        TaskState.Review => "review",
        TaskState.Approved => "approved",
        TaskState.PrOpen => "pr_open",
        TaskState.Blocked => "blocked",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    public static string Of(SubtaskState state) => state switch
    {
        SubtaskState.Todo => "todo",
        SubtaskState.Dev => "dev",
        SubtaskState.Qa => "qa",
        SubtaskState.Merged => "merged",
        SubtaskState.Blocked => "blocked",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };
}
