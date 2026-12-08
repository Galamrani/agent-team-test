using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// One job (SPEC.md §7.6.1): a developer builds, the tool runs the tests itself, an independent tester checks.
/// A failed test run or a FAIL report goes back to the developer, up to MAX_QA_ROUNDS.
/// </summary>
public sealed class DevQaLoop(Settings settings, IAgentTeam agents, TestGate gate)
{
    public async Task<JobResult> RunAsync(Run run, DevJob job, CancellationToken ct)
    {
        var tag = run.TagOf(job.Name);
        var subtask = Names.SubtaskOfJob(job.Name);
        var developer = Names.Developer(run.Slug, job.AgentSuffix);
        var tester = Names.Tester(run.Slug, job.AgentSuffix);
        var rounds = settings.Limits.MaxQaRounds;
        Feedback? feedback = null;

        for (var round = 1; round <= rounds; round++)
        {
            // -- developer
            await SetStatusAsync(run, subtask, SubtaskState.Dev, ct);
            if (round == 1) await DiscardQaLeftoversAsync(run, subtask, job, ct);
            var answers = run.State.AnswersFor(job.Name);
            run.Log.Info(tag, $"dev round {round} → {developer}");
            var dev = await agents.DevelopAsync(job with { Answer = PlanningStage.Join(answers) }, round, feedback, ct);
            if (answers.Count > 0) await run.UpdateAsync(s => s.WithAnswersDelivered(job.Name), ct);
            if (run.NoteTurn(developer, dev, job.Name)) return new JobStopped();

            string? noChange = null;
            switch (dev)
            {
                case DevBlocked blocked:
                    var question = $"{developer} is blocked: {blocked.Reason} {run.AnswerHint(job.Name)}";
                    await run.Log.AlertAsync(tag, question, ct);
                    return new JobBlocked(question, job.Name);
                case DevFailed failed:
                    return new JobBlocked($"{developer} did not finish: {failed.Why}", job.Name);
                case DevSilent:
                    return new JobBlocked($"{developer} produced nothing (usage limit or login?)", job.Name);
                case DevNoChange nothing:
                    noChange = nothing.Reason;
                    break;
            }

            // -- the tool's own test run
            var tests = await gate.RunAsync(job.Worktree, ct);
            if (tests is { Passed: false })
            {
                run.Log.Info(tag, "test gate FAILED → back to dev");
                feedback = new TestsFailed(tests, round);
                continue;
            }

            // -- independent tester (read-only)
            await SetStatusAsync(run, subtask, SubtaskState.Qa, ct);
            run.Log.Info(tag, $"QA round {round} → {tester}");
            var qa = await agents.TestAsync(job, round, noChange, ct);
            if (run.NoteTurn(tester, qa, job.Name)) return new JobStopped();
            switch (qa)
            {
                case QaPass:
                    run.Log.Info(tag, $"QA PASS (round {round})");
                    return new JobPassed(noChange);
                case QaFail fail:
                    run.Log.Info(tag, $"QA FAIL (round {round}) → back to dev");
                    feedback = new QaReported(fail.Report);
                    break;
                case QaFailed failed:
                    return new JobBlocked($"{tester} did not finish: {failed.Why}", job.Name);
                default:
                    return new JobBlocked($"{tester} produced nothing (usage limit or login?)", job.Name);
            }
        }

        var message = $"{job.Name} did not pass after {rounds} dev/QA rounds — reports are in {run.ReportsLocation}";
        await run.Log.AlertAsync(tag, message, ct);
        return new JobBlocked(message, job.Name);
    }

    static async Task SetStatusAsync(Run run, string? subtask, SubtaskState status, CancellationToken ct)
    {
        if (subtask is not null && run.State.Subtasks.Any(s => s.Id == subtask))
            await run.UpdateAsync(s => s.WithSubtask(subtask, x => x with { Status = status }), ct);
    }

    /// <summary>A run that stopped during QA may have left the tester's changes behind: never let them into a commit.</summary>
    static async Task DiscardQaLeftoversAsync(Run run, string? subtask, DevJob job, CancellationToken ct)
    {
        if (subtask is null || !run.State.Subtasks.Any(s => s.Id == subtask && s.DiscardLeftovers)) return;
        var restored = await job.Worktree.RestoreAsync(await job.Worktree.HeadAsync(ct), ct);
        if (restored.FilesDiscarded > 0) run.Log.Info(run.TagOf(job.Name), "changes left by an interrupted QA turn — discarded");
        await run.UpdateAsync(s => s.WithSubtask(subtask, x => x with { DiscardLeftovers = false }), ct);
    }
}
