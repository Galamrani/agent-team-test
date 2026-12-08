using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// Before any agent works on a new run (SPEC.md §7.3): the base is current, the task branch is free, the task
/// worktree is set up and the tests pass on the base. A stop leaves nothing behind: no state.json, the board still
/// shows todo, and the task worktree is gone. A resumed run instead reopens its task worktree.
/// </summary>
public sealed class StartChecks(Settings settings, ISourceControl git, WorktreeSetup setup, TestGate gate)
{
    public async Task<Outcome> RunAsync(Run run, RunOptions options, CancellationToken ct)
    {
        var id = run.Id;
        var remote = settings.Gates.Remote;
        var branch = run.State.IntegrationBranch;
        var configFile = settings.Project.InTeamFolder("config.sh");

        var baseBranch = settings.Project.BaseBranch.Length > 0 ? settings.Project.BaseBranch : await git.CurrentBranchAsync(ct);
        if (baseBranch is null) return Outcome.RepositoryBlocked($"the repository is on a detached HEAD; set BASE_BRANCH in {configFile}");
        run.Log.Info(run.Tag, $"=== {id}: {run.Item.Title}  (base {baseBranch} → branch {branch}) ===");

        switch (await git.CheckBaseAsync(baseBranch, ct))
        {
            case BaseBehind behind:
                return Outcome.RepositoryBlocked($"{baseBranch} is {Commits(behind.Commits)} behind {remote}/{baseBranch}: run git pull, then team run {id} again");
            case BaseDiverged diverged:
                return Outcome.RepositoryBlocked($"{baseBranch} and {remote}/{baseBranch} have diverged ({diverged.Ahead} and {diverged.Behind} commits): " +
                                                 $"bring {baseBranch} up to date, then team run {id} again");
            case BaseAhead ahead:
                run.Log.Info(run.Tag, $"{baseBranch} has {Commits(ahead.Commits)} that aren't on {remote}/{baseBranch}: they will be part of the PR");
                break;
            case BaseFetchFailed failed:
                run.Log.Raw(failed.Why);
                run.Log.Info(run.Tag, $"could not fetch {remote}: using local {baseBranch} as it is");
                break;
            case BaseNoRemote:
                run.Log.Info(run.Tag, $"could not fetch {remote}: using local {baseBranch} as it is");
                break;
        }

        var places = await git.FindBranchAsync(branch, ct);
        if (places == BranchPlaces.Remote)
            return Outcome.Blocked($"{remote} already has {branch} from an earlier run. Close its PR if it has one, then: git push {remote} --delete {branch}");
        var branchExisted = places.HasFlag(BranchPlaces.Local);

        IWorktree worktree;
        try
        {
            worktree = await git.EnsureWorktreeAsync(branch, baseBranch, ct);
            if (!worktree.Created)
            {
                // No state.json, so an earlier start never finished (Ctrl+C during setup): make it again.
                await worktree.RemoveAsync(deleteBranch: false, ct);
                worktree = await git.EnsureWorktreeAsync(branch, baseBranch, ct);
            }
        }
        catch (SourceControlException e)
        {
            return WorktreeFailed(run, branch, e);
        }

        if (!await setup.RunAsync(run, worktree, run.Tag, ct))
        {
            await worktree.RemoveAsync(deleteBranch: !branchExisted, ct);
            return Outcome.RepositoryBlocked($"SETUP_CMD failed in {branch}, see {run.Folder.Location}/logs/{WorktreeSetup.LogName(worktree)}");
        }

        if (!options.SkipBaseline && gate.IsConfigured)
        {
            var baseline = (await gate.RunAsync(worktree, ct))!;
            await run.Folder.SaveLogAsync("baseline.log", baseline.Output, ct);
            if (!baseline.Passed)
            {
                await worktree.RemoveAsync(deleteBranch: !branchExisted, ct);
                return Outcome.RepositoryBlocked($"TEST_CMD fails on {baseBranch} before any change: fix TEST_CMD or {baseBranch}, " +
                                                 $"or run with --skip-baseline. See {run.Folder.Location}/logs/baseline.log");
            }
        }

        run.TaskWorktree = worktree;
        await run.UpdateAsync(s => s with { BaseBranch = baseBranch, Stage = Stage.Planning, TaskWorktreeSetUp = true }, ct);
        return Outcome.Done();
    }

    /// <summary>A resumed run: the same base and branch; the task worktree is made again (and set up) if it is gone.</summary>
    public async Task<Outcome> ReopenAsync(Run run, CancellationToken ct)
    {
        var state = run.State;
        run.Log.Info(run.Tag, $"=== {run.Id}: {run.Item.Title}  (base {state.BaseBranch} → branch {state.IntegrationBranch}) ===");
        IWorktree worktree;
        try
        {
            worktree = await git.EnsureWorktreeAsync(state.IntegrationBranch, state.BaseBranch, ct);
        }
        catch (SourceControlException e)
        {
            return WorktreeFailed(run, state.IntegrationBranch, e);
        }

        if (worktree.Created || !state.TaskWorktreeSetUp)
        {
            await run.UpdateAsync(s => s with { TaskWorktreeSetUp = false }, ct);
            if (!await setup.RunAsync(run, worktree, run.Tag, ct))
                return Outcome.RepositoryBlocked($"SETUP_CMD failed in {state.IntegrationBranch}, see {run.Folder.Location}/logs/{WorktreeSetup.LogName(worktree)}");
            await run.UpdateAsync(s => s with { TaskWorktreeSetUp = true }, ct);
        }
        run.TaskWorktree = worktree;
        return Outcome.Done();
    }

    static Outcome WorktreeFailed(Run run, string branch, SourceControlException e)
    {
        run.Log.Info(run.Tag, $"!! git worktree add failed for {branch}");
        run.Log.Raw(e.Detail);
        return Outcome.RepositoryBlocked($"git worktree add failed for {branch} (see {run.RunLogLocation})");
    }

    internal static string Commits(int n) => n == 1 ? "1 commit" : $"{n} commits";
}
