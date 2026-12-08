namespace AgentTeam.Core.Domain;

/// <summary>A validated plan.json: the subtasks the planner split a task into.</summary>
public sealed record Plan(string Summary, IReadOnlyList<PlannedSubtask> Subtasks)
{
    /// <summary>A subtask titled "BLOCKED: ..." means the planner needs answers from you first.</summary>
    public PlannedSubtask? Question => Subtasks.FirstOrDefault(s => s.Title.StartsWith("BLOCKED:", StringComparison.Ordinal));

    public PlannedSubtask Subtask(string id) => Subtasks.First(s => s.Id == id);

    /// <summary>One line per subtask, as printed under "plan: ...".</summary>
    public IEnumerable<string> Outline() =>
        Subtasks.Select(s => $"   {s.Id}  {s.Title}" + (s.DependsOn.Count > 0 ? $"   (after {string.Join(", ", s.DependsOn)})" : ""));
}

public sealed record PlannedSubtask(
    string Id,
    string Title,
    string Description,
    IReadOnlyList<string> Acceptance,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> DependsOn);
