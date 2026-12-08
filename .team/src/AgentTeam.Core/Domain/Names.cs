using System.Text.RegularExpressions;

namespace AgentTeam.Core.Domain;

/// <summary>Every naming rule of SPEC.md §6.8 in one place: slugs, branches, worktree folders, agents, jobs.</summary>
public static partial class Names
{
    public const string PlanJob = "plan";
    public const string FixSuffix = "fix";

    /// <summary>"T1" → "t1", "PROJ-12" → "proj-12". Empty when the id has no letters or digits.</summary>
    public static string Slug(string taskId)
    {
        var slug = NonSlugCharacters().Replace(taskId.ToLowerInvariant(), "-").Trim('-');
        return slug.Length > 16 ? slug[..16] : slug;
    }

    public static string IntegrationBranch(string slug) => $"team/{slug}";

    public static string SubtaskBranch(string slug, string subtaskId) => $"team/{slug}-{subtaskId}";

    /// <summary>The worktree folder of a branch: team/t1 → t1, team/t1-s2 → t1-s2.</summary>
    public static string WorktreeFolder(string branch) =>
        branch.StartsWith("team/", StringComparison.Ordinal) ? branch[5..] : branch.Replace('/', '-');

    /// <summary>
    /// Is this branch (team/t1, team/t1-s2) or worktree folder (t1, t1-s2) part of the task? Exact names only:
    /// task api owns team/api and team/api-s2, never team/api-v2 or team/api-v2-s1.
    /// </summary>
    public static bool BelongsToTask(string slug, string name)
    {
        var folder = name.StartsWith("team/", StringComparison.Ordinal) ? name[5..] : name;
        if (folder == slug) return true;
        return folder.StartsWith(slug + "-s", StringComparison.Ordinal)
               && folder.Length > slug.Length + 2
               && folder[(slug.Length + 2)..].All(char.IsAsciiDigit);
    }

    // Agents. The runtime may add its own prefix (herdr does); tabs, alerts and logs use these short names.
    public static string Planner(string slug) => $"plan-{slug}";
    public static string Reviewer(string slug) => $"rev-{slug}";
    public static string Developer(string slug, string suffix) => $"dev-{slug}-{suffix}";
    public static string Tester(string slug, string suffix) => $"qa-{slug}-{suffix}";

    // Jobs: s1 (a subtask), s1m (its merge fix), fix0 (tests fail after merging), fix1.. (review fixes).
    public static string MergeFixJob(string subtaskId) => subtaskId + "m";
    public static string FixJob(int round) => $"fix{round}";

    /// <summary>The subtask a job works on: "s1" for s1 and s1m; null for fix jobs and the plan.</summary>
    public static string? SubtaskOfJob(string job)
    {
        var match = SubtaskJob().Match(job);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static bool IsFixJob(string job) => job.StartsWith(FixSuffix, StringComparison.Ordinal);

    public static string MergeMessage(string subtaskId, string title) => $"Merge {subtaskId}: {title}";

    [GeneratedRegex("[^a-z0-9]+")] private static partial Regex NonSlugCharacters();
    [GeneratedRegex("^(s[0-9]+)m?$")] private static partial Regex SubtaskJob();
}
