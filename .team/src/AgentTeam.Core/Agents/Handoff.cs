using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Agents;

/// <summary>
/// The handoff files in a worktree's .team/io/ (SPEC.md §6.7): their names, where they are, and the wording of
/// what the tool writes there. The fake agents of the self-test depend on these names.
/// </summary>
internal sealed class Handoff(string teamFolder)
{
    public const string Task = "task.md";
    public const string Plan = "plan.json";
    public const string PlanAssignment = "plan-task.md";
    public const string Guidelines = "GUIDELINES.md";
    public const string PullRequestText = "pr.md";
    public const string Scratch = "scratch";
    public const string IntegrationGateLog = "int-gate.log";

    public static string Spec(string job) => $"{job}-spec.md";
    public static string DevAssignment(string job, int round) => $"{job}-dev-r{round}-task.md";
    public static string DevNote(string job, int round) => $"{job}-dev-r{round}.md";
    public static string GateLog(string job, int round) => $"{job}-gate-r{round}.log";
    public static string QaAssignment(string job, int round) => $"{job}-qa-r{round}-task.md";
    public static string QaReport(string job, int round) => $"{job}-qa-r{round}.md";
    public static string ReviewAssignment(int round) => $"review-r{round}-task.md";
    public static string ReviewReport(int round) => $"review-r{round}.md";

    /// <summary>The io folder relative to a worktree: ".team/io".</summary>
    public string Folder { get; } = teamFolder.Length == 0 ? "io" : $"{teamFolder}/io";

    /// <summary>The path an agent sees, relative to its worktree: ".team/io/s1-spec.md".</summary>
    public string Relative(string file) => $"{Folder}/{file}";

    public string Directory(string worktree) => Path.Combine(worktree, Folder);

    public string In(string worktree, string file) => Path.Combine(Directory(worktree), file);

    // ---- what the tool writes ----------------------------------------------------------------

    public static string TaskText(TaskItem task) =>
        $"# Task {task.Id}: {task.Title}\n\n{task.Description}\n\n## Acceptance criteria\n{Bullets(task.Acceptance)}\n";

    public static string SubtaskText(PlannedSubtask s) =>
        $"# Subtask {s.Id}: {s.Title}\n\n{s.Description}\n\n" +
        $"## Acceptance criteria\n{Bullets(s.Acceptance)}\n\n" +
        $"## Expected files\n{Bullets(s.Files)}\n";

    public string MergeConflictText(string subtaskId, string integrationBranch) => $"""
        # Merge conflict on subtask {subtaskId}

        Other subtasks were merged into `{integrationBranch}` while you worked, and your branch now conflicts with it.

        1. Run `git merge {integrationBranch}` in this worktree.
        2. Resolve every conflict so that BOTH your subtask ({Relative(Spec(subtaskId))}) and the work already on `{integrationBranch}` keep working.
        3. Run the tests, then commit the merge.

        """;

    public string IntegrationFailureText(string testCommand, string integrationBranch) => $"""
        # Tests fail after merging the subtasks

        The output of `{testCommand}` on branch {integrationBranch} is in {Relative(IntegrationGateLog)}. Make it pass without weakening tests.

        """;

    public static string Bullets(IEnumerable<string> items) => string.Join("\n", items.Select(i => "- " + i));
}
