using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// Runs the subtasks in waves (SPEC.md §7.6): every subtask whose dependencies are merged, up to MAX_PARALLEL,
/// each in its own worktree with its own developer and tester, at the same time. Passed subtasks are merged one
/// at a time, in plan order; a conflict goes back to that subtask's developer, then through QA again.
/// </summary>
public sealed class BuildStage(Settings settings, ISourceControl git, WorktreeSetup setup, DevQaLoop loop, IAgentTeam agents)
{
    public async Task<Outcome> RunAsync(Run run, CancellationToken ct)
    {
        if (run.State.Stage != Stage.Building) return Outcome.Done();
        var plan = PlanValidator.Check(await run.Folder.LoadPlanAsync(ct), int.MaxValue).Plan;
        await run.UpdateAsync(s => s.WithUnmergedReset(), ct);   // blocked and interrupted subtasks are retried

        while (true)
        {
            var subtasks = run.State.Subtasks;
            var pending = Waves.Pending(subtasks);
            if (pending.Count == 0)
            {
                await run.UpdateAsync(s => s with { Stage = Stage.Reviewing }, ct);
                return Outcome.Done();
            }

            var wave = Waves.Next(subtasks, settings.Limits.MaxParallel);
            if (wave.Count == 0)
            {
                var message = $"{run.Id} cannot continue: subtasks {string.Join(" ", pending)} are blocked or wait on blocked work";
                await run.Log.AlertAsync(run.Tag, message, ct);
                return Outcome.Blocked(message);
            }

            run.Log.Info(run.Tag, "wave: " + string.Join(" ", wave));
            await RunWaveAsync(run, plan, wave, ct);
            if (run.AgentsDown)
            {
                var silent = run.SilentJobs;
                await run.UpdateAsync(s => s with
                {
                    Subtasks = s.Subtasks.Select(x => x.Status == SubtaskState.Blocked && silent.Contains(x.BlockedJob ?? x.Id)
                        ? x with { Status = SubtaskState.Todo, BlockedReason = null, BlockedJob = null }
                        : x).ToList(),
                }, ct);
                return run.AgentsDownOutcome;
            }
        }
    }

    async Task RunWaveAsync(Run run, Plan? plan, IReadOnlyList<string> wave, CancellationToken ct)
    {
        var prepared = new List<(string Id, IWorktree Worktree)>();
        foreach (var id in wave)
            if (await PrepareAsync(run, id, ct) is { } worktree) prepared.Add((id, worktree));

        var jobs = prepared.Select(p => new DevJob(p.Id, p.Id, p.Worktree, new SubtaskSpec(Planned(run, plan, p.Id)), run.State.IntegrationBranch));
        var results = await Task.WhenAll(jobs.Select(job => RunLoopAsync(run, job, ct)));

        // Merge one at a time, in plan order, so conflicts are dealt with one by one.
        for (var i = 0; i < prepared.Count; i++)
        {
            var (id, worktree) = prepared[i];
            switch (results[i])
            {
                case JobPassed:
                    await MergeAsync(run, id, worktree, ct);
                    break;
                case JobBlocked blocked:
                    await BlockAsync(run, id, blocked, ct);
                    break;
            }
        }
    }

    /// <summary>The subtask's worktree on team/&lt;slug&gt;-&lt;sid&gt;, set up. Setup counts only once RunState records it.</summary>
    async Task<IWorktree?> PrepareAsync(Run run, string id, CancellationToken ct)
    {
        var tag = run.TagOf(id);
        var branch = Names.SubtaskBranch(run.Slug, id);
        var integration = run.State.IntegrationBranch;
        try
        {
            var worktree = await git.EnsureWorktreeAsync(branch, integration, ct);
            if (!worktree.Created && !run.State.Subtask(id).SetUp)
            {
                await worktree.RemoveAsync(deleteBranch: false, ct);   // interrupted during setup: make it again
                worktree = await git.EnsureWorktreeAsync(branch, integration, ct);
            }
            if (worktree.Created || !run.State.Subtask(id).SetUp)
            {
                await run.UpdateAsync(s => s.WithSubtask(id, x => x with { SetUp = false }), ct);
                if (!await setup.RunAsync(run, worktree, tag, ct))
                {
                    var log = $"{run.Folder.Location}/logs/{WorktreeSetup.LogName(worktree)}";
                    run.Log.Info(tag, $"!! setup failed, see {log}");
                    await worktree.RemoveAsync(deleteBranch: false, ct);
                    await BlockAsync(run, id, new JobBlocked($"SETUP_CMD failed in {branch}, see {log}", id), ct);
                    return null;
                }
                await run.UpdateAsync(s => s.WithSubtask(id, x => x with { SetUp = true }), ct);
            }
            return worktree;
        }
        catch (SourceControlException e)
        {
            run.Log.Info(tag, $"!! git worktree add failed for {branch}");
            run.Log.Raw(e.Detail);
            await BlockAsync(run, id, new JobBlocked($"git worktree add failed for {branch} (see {run.RunLogLocation})", id), ct);
            return null;
        }
    }

    /// <summary>
    /// One loop, isolated from its siblings: an unexpected error blocks only this subtask, and when agents can't
    /// work the loop stops without being blocked. Ctrl+C is never caught here.
    /// </summary>
    async Task<JobResult> RunLoopAsync(Run run, DevJob job, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, run.AgentsDownToken);
        try
        {
            return await loop.RunAsync(run, job, stop.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new JobStopped();
        }
        catch (Exception e) when (e is not (OperationCanceledException or TeamException))
        {
            run.Log.Info(run.TagOf(job.Name), "!! unexpected error, see run.log");
            run.Log.Raw(e.ToString());
            return new JobBlocked("unexpected error, see run.log", job.Name);
        }
    }

    async Task MergeAsync(Run run, string id, IWorktree worktree, CancellationToken ct)
    {
        var tag = run.TagOf(id);
        var integration = run.State.IntegrationBranch;
        var branch = Names.SubtaskBranch(run.Slug, id);
        var message = Names.MergeMessage(id, run.State.Subtask(id).Title);
        var merged = await run.TaskWorktree!.MergeAsync(branch, message, ct);

        if (merged is MergeConflict)
        {
            run.Log.Info(tag, $"merge conflict with {integration} → back to dev");
            if (run.AgentsDown) return;
            var fix = new DevJob(Names.MergeFixJob(id), id, worktree, new MergeConflictSpec(id, integration), integration, MustContain: integration);
            switch (await RunLoopAsync(run, fix, ct))
            {
                case JobStopped:
                    return;
                case JobBlocked blocked:
                    await BlockAsync(run, id, blocked, ct);
                    return;
            }
            merged = await run.TaskWorktree.MergeAsync(branch, message, ct);
            if (merged is MergeConflict conflict)
            {
                await BlockAsync(run, id, new JobBlocked(
                    $"{branch} still conflicts with {integration} after the merge fix ({string.Join(" ", conflict.Files)})", fix.Name), ct);
                return;
            }
        }

        if (merged is MergeFailed failed)
        {
            var reason = string.Join(" ", failed.Reason.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
            run.Log.Info(tag, $"!! merging {branch} into {integration} failed: {reason}");
            await BlockAsync(run, id, new JobBlocked($"merging {branch} into {integration} failed: {reason}", id), ct);
            return;
        }

        run.Log.Info(tag, $"merged into {integration}");
        await run.UpdateAsync(s => s.WithSubtask(id, x => x with { Status = SubtaskState.Merged, BlockedReason = null, BlockedJob = null }), ct);
        await agents.ReleaseAsync([Names.Developer(run.Slug, id), Names.Tester(run.Slug, id)], ct);
        await worktree.RemoveAsync(deleteBranch: false, ct);   // its branch stays until team clean
    }

    static Task BlockAsync(Run run, string id, JobBlocked blocked, CancellationToken ct) =>
        run.UpdateAsync(s => s.WithSubtask(id, x => x with
        {
            Status = SubtaskState.Blocked,
            BlockedReason = blocked.Reason,
            BlockedJob = blocked.Job,
        }), ct);

    /// <summary>The subtask as planned (a hand-edited plan may have lost it: then its title is all there is).</summary>
    static PlannedSubtask Planned(Run run, Plan? plan, string id) =>
        plan?.Subtasks.FirstOrDefault(s => s.Id == id)
        ?? new PlannedSubtask(id, run.State.Subtask(id).Title, "", [run.State.Subtask(id).Title], [], run.State.Subtask(id).DependsOn);
}
