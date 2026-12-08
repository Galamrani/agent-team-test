using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;
using AgentTeam.Core.Workflow;

namespace AgentTeam.Core.Api;

/// <summary>
/// `team doctor` (SPEC.md §4.6): checks the tools, then proves the whole plumbing with your real agents: each
/// distinct agent setup is started and given a one-line file assignment through the normal turn protocol.
/// </summary>
internal sealed class Doctor(
    Settings settings, TeamTexts texts, IRunStore runs, IAgentRuntime runtime, ISourceControl git, ICodeHost host, IOperator human)
{
    public const string Group = "doctor";

    readonly List<DoctorLine> _lines = [];

    void Say(DoctorLevel level, string message)
    {
        var line = new DoctorLine(level, message);
        _lines.Add(line);
        human.Show(LogLine.Of(line.Render()));
    }

    bool Failed => _lines.Any(l => l.Level == DoctorLevel.Fail);

    public async Task<DoctorReport> RunAsync(TeamApi api, CancellationToken ct)
    {
        string location;
        bool keep;
        await using (var folder = await runs.OpenAsync(Group, ct))
        {
            location = folder.Location;
            var log = new RunLog(human, folder, screen: false);
            var statusUnreadable = await CheckAsync(api, folder, log, ct);
            await runtime.CloseGroupAsync(Group, ct);
            keep = Failed || statusUnreadable;
        }
        if (!keep) await runs.DeleteAsync(Group, ct);
        return new DoctorReport(_lines, $"{location}/run.log", $"{location}/logs/");
    }

    /// <summary>Every check in order. Returns true when the runtime's status field could not be read.</summary>
    async Task<bool> CheckAsync(TeamApi api, IRunFolder folder, RunLog log, CancellationToken ct)
    {
        // 1. the tools
        var vcs = await git.CheckAsync(ct);
        var agentsRuntime = await runtime.CheckAsync(probe: false, ct);
        foreach (var tool in new[] { vcs, agentsRuntime })
            Say(tool.Installed ? DoctorLevel.Ok : DoctorLevel.Fail, tool.Installed ? $"{tool.Tool} installed" : $"{tool.Tool} is not installed");
        if (Failed) return false;

        // 2. who commits
        if (!await git.HasIdentityAsync(ct)) Say(DoctorLevel.Fail, TeamApi.NoIdentity);

        // 3. pull requests
        var pr = await host.CheckAsync(probe: true, ct);
        if (!pr.Installed) Say(DoctorLevel.Warn, $"{pr.Tool} is not installed: PRs will not be opened");
        else if (pr.Answering != true) Say(DoctorLevel.Warn, $"{pr.Tool} is not logged in ({pr.Tool} auth login): PRs will not be opened");
        else Say(DoctorLevel.Ok, $"{pr.Tool} is logged in");

        // 4. remote, 5. test gate, 6. a stale base
        var remote = settings.Gates.Remote;
        var hasRemote = await git.HasRemoteAsync(ct);
        if (!hasRemote) Say(DoctorLevel.Warn, $"no git remote '{remote}': PRs will not be opened");
        if (settings.Project.TestCommand.Length == 0)
            Say(DoctorLevel.Warn, $"TEST_CMD is empty in {settings.Project.InTeamFolder("config.sh")}: there is no test gate");
        var baseBranch = settings.Project.BaseBranch.Length > 0 ? settings.Project.BaseBranch : await git.CurrentBranchAsync(ct);
        if (hasRemote && baseBranch is not null)
        {
            switch (await git.CheckBaseAsync(baseBranch, ct))
            {
                case BaseBehind behind:
                    Say(DoctorLevel.Warn, $"{baseBranch} is {StartChecks.Commits(behind.Commits)} behind {remote}/{baseBranch}: run git pull");
                    break;
                case BaseDiverged diverged:
                    Say(DoctorLevel.Warn, $"{baseBranch} and {remote}/{baseBranch} have diverged ({diverged.Ahead} and {diverged.Behind} commits): bring {baseBranch} up to date");
                    break;
            }
        }

        // 7. secrets in the committed config.sh
        foreach (var key in settings.SecretsInConfigSh)
            Say(DoctorLevel.Fail, $"{settings.Project.InTeamFolder("config.sh")} sets {key}: secrets belong in {settings.Project.InTeamFolder("config.local.sh")} or the environment (config.sh is committed)");

        // 8. local files stay out of git
        await api.KeepOutOfGitAsync(ct, warning => Say(DoctorLevel.Warn, warning));

        // 9. the runtime answers
        var answering = await runtime.CheckAsync(probe: true, ct);
        if (answering.Answering != true)
        {
            Say(DoctorLevel.Fail, $"{answering.Tool} does not answer — start {answering.Tool} and run this from one of its panes");
            return false;
        }
        Say(DoctorLevel.Ok, $"{answering.Tool} answers");

        // 10. one probe per distinct agent setup
        var quick = settings with { Limits = settings.Limits with { TurnTimeoutMinutes = 3, Nudges = 1 } };
        var agents = new FileHandoffAgents(quick, texts, runtime, folder, log, Group, task: null, () => git.RepositoryRoot);
        var number = 0;
        foreach (var setup in settings.Roles.All.Distinct())
        {
            number++;
            human.Show(LogLine.Of($"  ...   starting {setup.Kind} {setup.Args} — if it shows a prompt in herdr, answer it"));
            var result = await agents.ProbeAsync(setup, number, git.RepositoryRoot,
                () => Say(DoctorLevel.Ok, $"{setup.Kind} started in a new tab"), ct);
            switch (result)
            {
                case ProbeResult.DidNotStart:
                    Say(DoctorLevel.Fail, $"{setup.Kind} {setup.Args} did not start");
                    break;
                case ProbeResult.NoAnswer:
                    Say(DoctorLevel.Fail, $"{setup.Kind} did not complete a file assignment");
                    break;
                default:
                    Say(DoctorLevel.Ok, $"{setup.Kind} took a file assignment and wrote its answer");
                    break;
            }
        }

        // 11. herdr's status field
        if (!agents.StatusFieldUnrecognised) return false;
        Say(DoctorLevel.Warn, $"{answering.Tool}'s status field was not recognised; runs still work, on file checks alone (see {folder.Location}/run.log)");
        return true;
    }
}
