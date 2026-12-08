using AgentTeam.Core;
using AgentTeam.Core.Api;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Workflow;
using AgentTeam.Tests.Fakes;

namespace AgentTeam.Tests.Workflow;

/// <summary>The core with every port faked: a whole run in milliseconds, without herdr, git or agents.</summary>
public sealed class Harness
{
    public InMemoryBoard Board { get; } = new InMemoryBoard().With("T1", "Add rate limiting");
    public InMemoryRunStore Runs { get; } = new();
    public FakeSourceControl Git { get; } = new();
    public FakeShell Shell { get; } = new();
    public FakeCodeHost Host { get; } = new();
    public RecordingOperator Human { get; } = new();
    public ScriptedAgents Agents { get; } = new();
    public IdleRuntime Runtime { get; } = new();
    public Settings Settings { get; set; } = Settings.Defaults() with
    {
        Project = Settings.Defaults().Project with { TestCommand = "make test" },
    };

    public InMemoryRunFolder Folder(string slug = "t1") => Runs.Folder(slug);
    public RunState State(string slug = "t1") => Folder(slug).State!;
    public SubtaskState Status(string id, string slug = "t1") => State(slug).Subtask(id).Status;
    public FakeWorktree Worktree(string branch) => Git.Worktrees[branch];

    public async Task<Outcome> RunAsync(string id = "T1", bool approved = true, bool skipBaseline = false)
    {
        var task = Board.Get(id);
        var slug = Names.Slug(id);
        await using var folder = await Runs.OpenAsync(slug, default);
        using var runner = new TaskRunner(Settings, Board, Git, Host, Shell, Human, _ => Agents);
        return await runner.RunAsync(task, slug, folder, new RunOptions(approved, skipBaseline), default);
    }

    public TeamApi Api() => new(Settings, TeamTestTexts.Roles, Board, Runs, Runtime, Git, Host, Shell, Human) { AgentsFactory = _ => Agents };

    /// <summary>A run left at <paramref name="stage"/> by an earlier attempt.</summary>
    public Harness Resumable(Stage stage, SubtaskState subtasks = SubtaskState.Merged)
    {
        Git.LocalBranches.Add("team/t1");
        Folder().Plan = ScriptedAgents.ThreeSubtasks;
        Folder().State = new RunState
        {
            TaskId = "T1",
            BaseBranch = "main",
            IntegrationBranch = "team/t1",
            Stage = stage,
            TaskWorktreeSetUp = true,
            PlanApproved = stage >= Stage.Building,
            Subtasks = new[] { "s1", "s2", "s3" }.Select(id => new SubtaskRun(id, id, id == "s3" ? ["s1", "s2"] : [], subtasks, SetUp: true)).ToList(),
            PullRequest = stage >= Stage.Publishing ? new PullRequestText("Add the thing", "body") : null,
            PrUrl = stage == Stage.Done ? "https://example.com/pr/7" : null,
        };
        return this;
    }
}
