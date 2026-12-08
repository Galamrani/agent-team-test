using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Ports;

/// <summary>
/// Where tasks live (tasks.json today; Jira or GitHub Issues later). The core reads a task's text once, at the
/// start of a run, and afterwards only writes a copy of the run's progress.
/// </summary>
public interface ITaskBoard
{
    Task<IReadOnlyList<TaskItem>> ListAsync(CancellationToken ct);

    Task<TaskItem?> FindAsync(string taskId, CancellationToken ct);

    /// <summary>Adds a todo task. The board picks the id.</summary>
    Task<TaskItem> AddAsync(NewTask task, CancellationToken ct);

    /// <summary>Writes status, branch, PR and subtasks. A task that is not on the board is left alone.</summary>
    Task SaveProgressAsync(string taskId, TaskProgress progress, CancellationToken ct);
}
