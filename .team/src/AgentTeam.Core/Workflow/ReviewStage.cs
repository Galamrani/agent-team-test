using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// The merged branch must pass the tests, then the reviewer (read-only) checks the whole change (SPEC.md §7.7).
/// CHANGES sends a fix through developer ⇄ QA and back to review; the last round's CHANGES blocks without a fix.
/// On APPROVE the reviewer has also written the pull request text.
/// </summary>
public sealed class ReviewStage(Settings settings, IAgentTeam agents, TestGate gate, DevQaLoop loop)
{
    public async Task<Outcome> RunAsync(Run run, CancellationToken ct)
    {
        if (run.State.Stage != Stage.Reviewing) return Outcome.Done();
        var worktree = run.TaskWorktree!;

        var tests = await gate.RunAsync(worktree, ct);
        if (tests is { Passed: false })
        {
            run.Log.Info(run.Tag, "tests fail on the merged branch → fix round");
            var integrationFix = await FixAsync(run, Names.FixJob(0), new IntegrationTestsFailedSpec(tests), ct);
            if (integrationFix is not JobPassed) return Stop(run, integrationFix);
        }

        var reviewer = Names.Reviewer(run.Slug);
        var planJson = await run.Folder.LoadPlanAsync(ct) ?? "";
        var rounds = settings.Limits.MaxReviewRounds;
        string? noChange = null;
        for (var round = 1; round <= rounds; round++)
        {
            run.Log.Info(run.Tag, $"review round {round} → {reviewer}");
            var turn = await agents.ReviewAsync(new ReviewJob(worktree, run.State.BaseBranch, planJson, noChange), round, ct);
            if (run.NoteTurn(reviewer, turn)) return run.AgentsDownOutcome;
            switch (turn)
            {
                case ReviewApprove approve:
                    run.Log.Info(run.Tag, "reviewer APPROVED");
                    await run.UpdateAsync(s => s with { PullRequest = new PullRequestText(approve.Title, approve.Body), Stage = Stage.Publishing }, ct);
                    await agents.ReleaseAsync([reviewer, Names.Developer(run.Slug, Names.FixSuffix), Names.Tester(run.Slug, Names.FixSuffix)], ct);
                    return Outcome.Done();

                case ReviewChanges changes when round < rounds:
                    run.Log.Info(run.Tag, $"reviewer asked for changes → fix round {round}");
                    var fixedIt = await FixAsync(run, Names.FixJob(round), new ReviewFixSpec(changes.Report), ct);
                    if (fixedIt is not JobPassed done) return Stop(run, fixedIt);
                    noChange = done.NoChangeReason;
                    break;

                case ReviewChanges:
                    // The last round's CHANGES starts no fix: it would reach the branch unreviewed.
                    await run.Log.AlertAsync(run.Tag, $"{run.Id} was not approved after {rounds} review rounds — see {run.ReportsLocation}", ct);
                    return Outcome.Blocked($"the reviewer still asks for changes after {rounds} rounds — see {run.ReportsLocation}");

                case ReviewFailed failed:
                    return Outcome.Blocked($"the reviewer did not finish: {failed.Why}");

                default:
                    return Outcome.Blocked($"{reviewer} produced nothing (usage limit or login?): check its tab, then team run {run.Id} again");
            }
        }
        return Outcome.Blocked($"{run.Id} was not approved");
    }

    /// <summary>Fixes are made on the task branch itself, compared against where it is when the fix starts.</summary>
    async Task<JobResult> FixAsync(Run run, string job, Spec spec, CancellationToken ct)
    {
        var worktree = run.TaskWorktree!;
        var head = await worktree.HeadAsync(ct);
        return await loop.RunAsync(run, new DevJob(job, Names.FixSuffix, worktree, spec, head), ct);
    }

    static Outcome Stop(Run run, JobResult result) =>
        result is JobBlocked blocked ? Outcome.Blocked(blocked.Reason, blocked.Job) : run.AgentsDownOutcome;
}
