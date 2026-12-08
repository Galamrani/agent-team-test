using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// The whole pipeline for one task: start checks → plan → (you approve) → developer ⇄ QA in waves → review →
/// push and PR. Every stage skips what <see cref="RunState"/> already records as finished, so running the same
/// task again resumes where it stopped.
/// </summary>
public sealed class TaskRunner(
    Settings settings, ITaskBoard board, ISourceControl git, ICodeHost host, IShell shell, IOperator human,
    Func<Run, IAgentTeam> agentsFor) : IDisposable
{
    readonly TestGate _gate = new(shell, settings.Project);

    public async Task<Outcome> RunAsync(TaskItem task, string slug, IRunFolder folder, RunOptions options, CancellationToken ct)
    {
        using var run = await Run.OpenAsync(task, slug, folder, board, human, ct);
        var outcome = await RunStagesAsync(run, options, ct);
        if (outcome is BlockedOutcome blocked && run.Saved)
            await run.UpdateAsync(s => s with { Blocked = new BlockedFlag(blocked.Message, blocked.Job) }, ct);
        run.Log.Plain(Summary(task.Id, outcome));
        return outcome;
    }

    async Task<Outcome> RunStagesAsync(Run run, RunOptions options, CancellationToken ct)
    {
        if (run.State.Stage == Stage.Done)
        {
            run.Log.Plain($"{run.Id} already has a PR: {run.State.PrUrl}   (start over with: team clean {run.Id} --reset)");
            return Outcome.Done($"PR {run.State.PrUrl}");
        }
        var branch = run.State.IntegrationBranch;
        if (!run.IsNew && !(await git.FindBranchAsync(branch, ct)).HasFlag(BranchPlaces.Local))
            return Outcome.Blocked($"branch {branch} is gone; team clean {run.Id} --reset to start over");

        var p = Stages(run);
        if (run.State.Stage == Stage.Publishing)
        {
            run.Log.Info(run.Tag, $"{run.Id} is already approved — retrying the push and PR only");
            return await p.Publish.RunAsync(run, ct);
        }

        Outcome o;
        if (!(o = run.IsNew ? await p.Start.RunAsync(run, options, ct) : await p.Start.ReopenAsync(run, ct)).IsDone) return o;
        if (!(o = await p.Planning.RunAsync(run, ct)).IsDone) return o;                   // Blocked: planner failed or has questions
        if (!(o = await p.Approval.RunAsync(run, options.Approved, ct)).IsDone) return o; // Paused: waiting for your OK
        if (!(o = await p.Build.RunAsync(run, ct)).IsDone) return o;                      // Blocked: a subtask did not pass
        if (!(o = await p.Review.RunAsync(run, ct)).IsDone) return o;                     // Blocked: not approved in time
        return await p.Publish.RunAsync(run, ct);
    }

    sealed record Pipeline(StartChecks Start, PlanningStage Planning, ApprovalStep Approval, BuildStage Build, ReviewStage Review, PublishStage Publish);

    Pipeline Stages(Run run)
    {
        var agents = agentsFor(run);
        var setup = new WorktreeSetup(shell, settings.Project);
        var loop = new DevQaLoop(settings, agents, _gate);
        return new Pipeline(
            new StartChecks(settings, git, setup, _gate),
            new PlanningStage(settings, agents),
            new ApprovalStep(settings, agents, human),
            new BuildStage(settings, git, setup, loop, agents),
            new ReviewStage(settings, agents, _gate, loop),
            new PublishStage(settings, git, host));
    }

    /// <summary>The one line printed after each task.</summary>
    public static string Summary(string taskId, Outcome outcome) => outcome switch
    {
        DoneOutcome => $"{taskId} done: {outcome.Message}",
        PausedOutcome => $"{taskId} paused: {outcome.Message}",
        BlockedOutcome => $"{taskId} blocked: {outcome.Message}",
        _ => $"{taskId} failed: {outcome.Message}",
    };

    public void Dispose() => _gate.Dispose();
}
