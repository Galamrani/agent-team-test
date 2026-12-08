namespace AgentTeam.Core.Domain;

/// <summary>Which subtasks can run now: todo, with every dependency merged, in plan order.</summary>
public static class Waves
{
    public static IReadOnlyList<string> Pending(IReadOnlyList<SubtaskRun> subtasks) =>
        subtasks.Where(s => s.Status != SubtaskState.Merged).Select(s => s.Id).ToList();

    public static IReadOnlyList<string> Ready(IReadOnlyList<SubtaskRun> subtasks)
    {
        var merged = subtasks.Where(s => s.Status == SubtaskState.Merged).Select(s => s.Id).ToHashSet();
        return subtasks
            .Where(s => s.Status == SubtaskState.Todo && s.DependsOn.All(merged.Contains))
            .Select(s => s.Id)
            .ToList();
    }

    /// <summary>The next wave: the first <paramref name="maxParallel"/> ready subtasks (at least one).</summary>
    public static IReadOnlyList<string> Next(IReadOnlyList<SubtaskRun> subtasks, int maxParallel) =>
        Ready(subtasks).Take(Math.Max(1, maxParallel)).ToList();
}
