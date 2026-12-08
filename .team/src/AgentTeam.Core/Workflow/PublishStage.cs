using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// Pushes the task branch and opens the pull request with the reviewer's text (SPEC.md §7.8). Runs from the main
/// checkout, so it can be retried after the worktrees are gone. A failure is Failed: running again retries only this.
/// </summary>
public sealed class PublishStage(Settings settings, ISourceControl git, ICodeHost host)
{
    public async Task<Outcome> RunAsync(Run run, CancellationToken ct)
    {
        var outcome = await PublishAsync(run, ct);
        run.Log.Info(run.Tag, $"=== {run.Id} finished. Reports: {run.ReportsLocation}   Clean up with: team clean {run.Id} ===");
        return outcome;
    }

    async Task<Outcome> PublishAsync(Run run, CancellationToken ct)
    {
        var branch = run.State.IntegrationBranch;
        var gates = settings.Gates;
        if (!gates.OpenPullRequest) return Skip(run, $"OPEN_PR=0 — branch {branch} is ready, not pushed");
        if (!await git.HasRemoteAsync(ct)) return Skip(run, $"no git remote '{gates.Remote}' — branch {branch} is ready, not pushed");
        var health = await host.CheckAsync(probe: false, ct);
        if (!health.Installed) return Skip(run, $"{health.Tool} is not installed — branch {branch} is ready, not pushed");

        var push = await git.PushAsync(branch, ct);
        run.Log.Raw(push.Detail);
        if (!push.Succeeded) return Fail(run, $"!! git push failed (see {run.RunLogLocation})", $"git push failed (see {run.RunLogLocation})");

        var text = run.State.PullRequest;
        var title = text?.Title is { Length: > 0 } t ? t : $"{run.Id}: {run.Item.Title}";
        var body = text?.Body ?? "";
        await run.Folder.SaveReportAsync("pr-body.md", body, ct);
        var pr = await host.EnsurePullRequestAsync(new PrDraft(run.State.BaseBranch, branch, title, body, gates.DraftPullRequest), ct);
        run.Log.Raw(pr.Detail);
        if (!pr.Succeeded)
            return Fail(run, $"!! {health.Tool} pr create failed (see {run.RunLogLocation}) — the branch is pushed",
                        $"{health.Tool} pr create failed, the branch is pushed (see {run.RunLogLocation})");

        run.Log.Info(run.Tag, $"PR opened: {pr.Url}");
        await run.UpdateAsync(s => s with { Stage = Stage.Done, PrUrl = pr.Url }, ct);
        return Outcome.Done($"PR {pr.Url}");
    }

    static Outcome Skip(Run run, string message)
    {
        run.Log.Info(run.Tag, message);
        return Outcome.Done(message);
    }

    static Outcome Fail(Run run, string line, string reason)
    {
        run.Log.Info(run.Tag, line);
        run.Log.Info(run.Tag, $"fix the problem, then run: team run {run.Id}   (only the push and PR are retried)");
        return Outcome.Failed(reason);
    }
}
