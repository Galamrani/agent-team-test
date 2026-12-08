using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Api;

/// <summary>
/// `team clean ID [--reset]` (SPEC.md §4.5): closes the task's workspaces, removes its worktrees and subtask
/// branches, exact names only. Keeps the task branch and the reports, unless --reset, which also starts the task over.
/// </summary>
internal sealed class Cleaner(Settings settings, IRunStore runs, IAgentRuntime runtime, ISourceControl git, ITaskBoard board)
{
    public async Task<CleanResult> CleanAsync(string taskId, string slug, IRunFolder folder, bool reset, CancellationToken ct)
    {
        await runtime.CloseGroupAsync(slug, ct);
        var removed = await git.RemoveTaskAsync(slug, keepIntegrationBranch: !reset, ct);
        var messages = removed.Select(path => $"removed worktree {path}").ToList();
        var branch = Names.IntegrationBranch(slug);

        if (!reset)
        {
            messages.Add($"kept branch {branch} and reports in {folder.Location}/reports/");
            return new CleanResult(removed, messages);
        }

        var remote = settings.Gates.Remote;
        if ((await git.FindBranchAsync(branch, ct)).HasFlag(BranchPlaces.Remote))
            messages.Add($"{remote} still has {branch}. Close its PR if it has one, then: git push {remote} --delete {branch}");
        await runs.DeleteAsync(slug, ct);
        await board.SaveProgressAsync(taskId, TaskProgress.Reset, ct);
        messages.Add($"{taskId} reset to todo");
        return new CleanResult(removed, messages);
    }
}
