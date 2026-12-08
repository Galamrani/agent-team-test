using AgentTeam.Adapters.Board.JsonFile;
using AgentTeam.Adapters.CodeHost.GitHub;
using AgentTeam.Adapters.Config;
using AgentTeam.Adapters.RunStore.Files;
using AgentTeam.Adapters.Runtime.Herdr;
using AgentTeam.Adapters.Shell;
using AgentTeam.Adapters.SourceControl.Git;
using AgentTeam.Core;
using AgentTeam.Core.Api;
using AgentTeam.Core.Ports;

namespace AgentTeam.Cli;

/// <summary>
/// The composition root: the only file that names adapter classes. Loads the settings, creates one adapter per
/// port (chosen by BOARD, RUNTIME, CODE_HOST) and hands them to <see cref="TeamApi"/>. No DI container.
/// </summary>
internal static class Composition
{
    public static async Task<(TeamApi Api, ConsoleOperator Human)> BuildAsync(string teamDirectory, CancellationToken ct)
    {
        var config = await ConfigSh.LoadAsync(teamDirectory, ct);   // config.sh, then config.local.sh, then the environment
        var git = await GitSourceControl.OpenAsync(teamDirectory, config.Get("WORKTREE_ROOT", ""), config.Get("REMOTE", "origin"), ct);
        var teamFolder = git.TeamFolder;
        var team = teamFolder.Length == 0 ? git.RepositoryRoot : Path.Combine(git.RepositoryRoot, teamFolder);
        var settings = config.ToSettings(teamFolder);
        var human = new ConsoleOperator(settings.Gates.NotifyCommand);
        var runsLocation = settings.Project.InTeamFolder("runs");
        var runs = new FileRunStore(Path.Combine(team, "runs"), runsLocation);

        ITaskBoard board = config.Get("BOARD", "json") switch
        {
            "json" => new JsonFileBoard(Path.Combine(team, "tasks.json")),
            var other => throw new TeamException($"unknown BOARD '{other}' in config.sh"),
        };
        IAgentRuntime runtime = config.Get("RUNTIME", "herdr") switch
        {
            "herdr" => new HerdrRuntime(runs.Root, HerdrOptions.From(config.Get), scope: git.RepositoryRoot),
            var other => throw new TeamException($"unknown RUNTIME '{other}' in config.sh"),
        };
        ICodeHost host = config.Get("CODE_HOST", "github") switch
        {
            "github" => new GitHubCli(git.RepositoryRoot),
            var other => throw new TeamException($"unknown CODE_HOST '{other}' in config.sh"),
        };

        var api = new TeamApi(settings, ReadTexts(team), board, runs, runtime, git, host, new BashShell(), human);
        return (api, human);
    }

    /// <summary>The role files and docs/GUIDELINES.md of this (the main checkout's) tool folder. A missing file is empty.</summary>
    static TeamTexts ReadTexts(string team)
    {
        string Read(string relative)
        {
            var path = Path.Combine(team, relative);
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        return new TeamTexts(Read("roles/planner.md"), Read("roles/dev.md"), Read("roles/qa.md"), Read("roles/reviewer.md"), Read("docs/GUIDELINES.md"));
    }
}
