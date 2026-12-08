using AgentTeam.Core;
using AgentTeam.Core.Agents;
using AgentTeam.Core.Api;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;
using AgentTeam.Tests.Fakes;

namespace AgentTeam.Tests.Workflow;

public class StartCheckTests
{
    static async Task AssertStoppedBeforePlanning(Harness h, Outcome outcome, string message)
    {
        var blocked = Assert.IsType<BlockedOutcome>(outcome);
        Assert.Contains(message, blocked.Message);
        Assert.Equal(0, h.Agents.Count("plan"));
        Assert.Null(h.Folder().State);                              // nothing saved
        Assert.Equal(TaskState.Todo, h.Board.Get("T1").Status);    // the board still shows todo
        await Task.CompletedTask;
    }

    [Fact]
    public async Task AStaleBaseStops()
    {
        var h = new Harness();
        h.Git.Base = new BaseBehind(3);
        var outcome = await h.RunAsync();
        await AssertStoppedBeforePlanning(h, outcome, "main is 3 commits behind origin/main: run git pull, then team run T1 again");
        Assert.True(outcome.StopsAll);
    }

    [Fact]
    public async Task ADivergedBaseStops()
    {
        var h = new Harness();
        h.Git.Base = new BaseDiverged(Behind: 3, Ahead: 2);
        await AssertStoppedBeforePlanning(h, await h.RunAsync(), "main and origin/main have diverged (2 and 3 commits)");
    }

    [Fact]
    public async Task ABaseAheadOrOfflineOnlyWarns()
    {
        var h = new Harness();
        h.Git.Base = new BaseAhead(2);
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Contains("main has 2 commits that aren't on origin/main: they will be part of the PR", h.Human.Output);

        var offline = new Harness();
        offline.Git.Base = new BaseFetchFailed("no network");
        Assert.IsType<DoneOutcome>(await offline.RunAsync());
        Assert.Contains("could not fetch origin: using local main as it is", offline.Human.Output);
    }

    [Fact]
    public async Task FailingTestsOnTheBaseStopAndLeaveNothingBehind()
    {
        var h = new Harness();
        h.Shell.Script = (_, _) => ShellEnd.Failed;
        var outcome = await h.RunAsync();
        await AssertStoppedBeforePlanning(h, outcome, "TEST_CMD fails on main before any change: fix TEST_CMD or main, or run with --skip-baseline. See .team/runs/t1/logs/baseline.log");
        Assert.True(h.Worktree("team/t1").Removed);
        Assert.DoesNotContain("team/t1", h.Git.LocalBranches);   // it had no commits of its own
        Assert.True(h.Folder().Logs.ContainsKey("baseline.log"));
    }

    [Fact]
    public async Task SkipBaselineDoesNotRunTheTestsOnTheBase()
    {
        var h = new Harness();
        var runs = 0;
        h.Shell.Script = (_, _) => runs++ == 0 ? ShellEnd.Failed : ShellEnd.Passed;
        Assert.IsType<DoneOutcome>(await h.RunAsync(skipBaseline: true));
    }

    [Fact]
    public async Task ABranchOnlyOnTheRemoteStopsThisTaskOnly()
    {
        var h = new Harness();
        h.Git.RemoteBranches.Add("team/t1");
        var outcome = await h.RunAsync();
        await AssertStoppedBeforePlanning(h, outcome, "origin already has team/t1 from an earlier run. Close its PR if it has one, then: git push origin --delete team/t1");
        Assert.False(outcome.StopsAll);
    }

    [Fact]
    public async Task ADetachedHeadStops()
    {
        var h = new Harness();
        h.Git.Current = null;
        await AssertStoppedBeforePlanning(h, await h.RunAsync(), "the repository is on a detached HEAD; set BASE_BRANCH in .team/config.sh");
    }

    [Fact]
    public async Task ALeftoverTaskWorktreeIsMadeAgainAndSetUp()
    {
        var h = new Harness();
        h.Settings = h.Settings with { Project = h.Settings.Project with { SetupCommand = "npm ci" } };
        var leftover = (FakeWorktree)await h.Git.EnsureWorktreeAsync("team/t1", "main", default);   // Ctrl+C during setup
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.True(leftover.Removed);
        Assert.Contains("setup in t1: npm ci", h.Human.Output);
    }

    [Fact]
    public async Task AFailedSetupStops()
    {
        var h = new Harness();
        h.Settings = h.Settings with { Project = h.Settings.Project with { SetupCommand = "npm ci" } };
        h.Shell.Script = (command, _) => command == "npm ci" ? ShellEnd.Failed : ShellEnd.Passed;
        var outcome = await h.RunAsync();
        await AssertStoppedBeforePlanning(h, outcome, "SETUP_CMD failed in team/t1, see .team/runs/t1/logs/setup-t1.log");
        Assert.True(outcome.StopsAll);
    }
}

public class ResumeTests
{
    [Fact]
    public async Task FromPlanningAValidPlanIsReused()
    {
        var h = new Harness().Resumable(Stage.Planning, SubtaskState.Todo);
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Equal(0, h.Agents.Count("plan"));
        Assert.DoesNotContain("planning →", h.Human.Output);
        Assert.Equal([1], h.Folder().KeptAttempts);   // the earlier attempt's reports and logs are kept
        Assert.Equal(2, h.State().Attempt);
    }

    [Fact]
    public async Task FromAwaitingApprovalYourEditCounts()
    {
        var h = new Harness().Resumable(Stage.AwaitingApproval, SubtaskState.Todo);
        h.Folder().Plan = """{"subtasks":[{"id":"s1","title":"only one","description":"d","acceptance":["a"]}]}""";
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Equal(["only one"], h.State().Subtasks.Select(s => s.Title));
    }

    [Fact]
    public async Task ABrokenPlanEditBlocksWithoutCallingThePlanner()
    {
        var h = new Harness().Resumable(Stage.AwaitingApproval, SubtaskState.Todo);
        h.Folder().Plan = """{"subtasks":[{"id":"s1","title":"t","description":"d","acceptance":["a"],"depends_on":["s1"]}]}""";
        var outcome = await h.RunAsync();
        var blocked = Assert.IsType<BlockedOutcome>(outcome);
        Assert.StartsWith("plan.json is not valid: Subtask ids must be unique", blocked.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix it, then: team run T1 --yes", blocked.Message, StringComparison.Ordinal);
        Assert.Equal(0, h.Agents.Count("plan"));
        Assert.Contains("depends_on\":[\"s1\"]", h.Folder().Plan);   // your file is left as it is
    }

    [Fact]
    public async Task FromBuildingMergedSubtasksAreKept()
    {
        var h = new Harness().Resumable(Stage.Building);
        h.Folder().State = h.State().WithSubtask("s1", s => s with { Status = SubtaskState.Blocked });
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Equal(["s1"], h.Agents.DevJobs.Where(j => !j.Name.StartsWith("fix", StringComparison.Ordinal)).Select(j => j.Name).Distinct());
        Assert.Contains("wave: s1", h.Human.Output);
        Assert.DoesNotContain("wave: s2", h.Human.Output);
    }

    [Fact]
    public async Task QaLeftoversAreDiscardedBeforeTheNextDeveloperTurn()
    {
        var h = new Harness().Resumable(Stage.Building);
        h.Folder().State = h.State().WithSubtask("s3", s => s with { Status = SubtaskState.Qa });
        var worktree = (FakeWorktree)await h.Git.EnsureWorktreeAsync("team/t1-s3", "team/t1", default);
        worktree.Uncommitted.Add("stray.txt");
        h.Agents.Develop = (job, _, _) =>
        {
            Assert.DoesNotContain("stray.txt", ((FakeWorktree)job.Worktree).Uncommitted);
            return new DevDone();
        };
        Assert.IsType<DoneOutcome>(await h.RunAsync());
    }

    [Fact]
    public async Task FromReviewingTheGateRunsAgainAndReviewStartsAtRoundOne()
    {
        var h = new Harness().Resumable(Stage.Reviewing);
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Equal(["review r1"], h.Agents.Calls);
        Assert.Contains(h.Shell.Runs, r => r.Directory == "/worktrees/t1");
    }

    [Fact]
    public async Task FromPublishingOnlyThePushAndPrAreRetried()
    {
        var h = new Harness().Resumable(Stage.Publishing);
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Empty(h.Agents.Calls);
        Assert.Empty(h.Shell.Runs);
    }

    [Fact]
    public async Task ADoneTaskIsNotRunAgain()
    {
        var h = new Harness().Resumable(Stage.Done);
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Contains("T1 already has a PR: https://example.com/pr/7   (start over with: team clean T1 --reset)", h.Human.Output);
        Assert.Empty(h.Agents.Calls);
    }

    [Fact]
    public async Task ABoardThatDisagreesIsSetBack()
    {
        var h = new Harness().Resumable(Stage.Done);
        h.Board.Set("T1", TaskState.Todo);
        await h.RunAsync();
        Assert.Equal(TaskState.PrOpen, h.Board.Get("T1").Status);
        Assert.Contains("T1 showed todo on the board; set back to pr_open. To start over: team clean T1 --reset", h.Human.Output);
    }

    [Fact]
    public async Task AGoneBranchBlocks()
    {
        var h = new Harness().Resumable(Stage.Building);
        h.Git.LocalBranches.Remove("team/t1");
        var blocked = Assert.IsType<BlockedOutcome>(await h.RunAsync());
        Assert.Equal("branch team/t1 is gone; team clean T1 --reset to start over", blocked.Message);
    }

    [Fact]
    public async Task AnInterruptedSubtaskSetupIsRedone()
    {
        var h = new Harness().Resumable(Stage.Building, SubtaskState.Todo);
        h.Settings = h.Settings with { Project = h.Settings.Project with { SetupCommand = "npm ci" } };
        h.Folder().State = h.State() with { Subtasks = h.State().Subtasks.Select(s => s with { SetUp = false }).ToList() };
        var leftover = (FakeWorktree)await h.Git.EnsureWorktreeAsync("team/t1-s1", "team/t1", default);
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.True(leftover.Removed);
        Assert.Contains("setup in t1-s1: npm ci", h.Human.Output);
        Assert.All(h.State().Subtasks, s => Assert.True(s.SetUp));
    }

    [Fact]
    public async Task ANewerStateFileIsRefused()
    {
        var h = new Harness().Resumable(Stage.Building);
        h.Folder().UnknownVersion = 2;
        var e = await Assert.ThrowsAsync<TeamException>(() => h.RunAsync());
        Assert.Equal(".team/runs/t1/state.json was written by a newer team (format 2): update team, or team clean T1 --reset", e.Message);
    }
}

public class AnswerTests
{
    [Fact]
    public async Task ABlockedDeveloperGetsYourAnswerInItsNextAssignment()
    {
        var h = new Harness();
        h.Agents.Develop = (job, _, _) => job.Name == "s2" && job.Answer is null ? new DevBlocked("which API version?") : new DevDone();
        var outcome = await h.RunAsync();
        Assert.IsType<BlockedOutcome>(outcome);
        Assert.Contains(h.Human.Alerts, a => a == "dev-t1-s2 is blocked: which API version? Answer with: team answer T1 s2 \"…\", then team run T1");

        var answer = await h.Api().AnswerAsync("T1", null, "v2 only", default);
        Assert.Equal("saved: the developer of T1 s2 gets your answer on the next run: team run T1", answer.Message);
        Assert.Equal("v2 only\n", h.Folder().Reports["answer-s2-1.md"]);

        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Equal("v2 only", h.Agents.DevJobs.Last(j => j.Name == "s2" && j.Answer is not null).Answer);
        Assert.All(h.State().Answers, a => Assert.True(a.Delivered));
    }

    [Fact]
    public async Task ThePlannersQuestionsAreAnsweredTheSameWay()
    {
        var h = new Harness();
        h.Agents.Plan = job => job.Answer is null
            ? ScriptedAgents.Planned("""{"subtasks":[{"id":"s1","title":"BLOCKED: questions","description":"Redis or memory?","acceptance":["a"]}]}""")
            : ScriptedAgents.Planned(ScriptedAgents.ThreeSubtasks);
        var blocked = Assert.IsType<BlockedOutcome>(await h.RunAsync());
        Assert.Equal("plan", blocked.Job);
        Assert.EndsWith("Answer with: team answer T1 \"…\", then team run T1", blocked.Message, StringComparison.Ordinal);
        Assert.Null(h.Folder().Plan);
        Assert.NotNull(h.Folder().BlockedPlan);

        Assert.Contains("the planner of T1", (await h.Api().AnswerAsync("T1", null, "Redis", default)).Message);
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Equal("Redis", h.Agents.PlanJobs[1].Answer);
    }

    [Fact]
    public async Task AnswersAreRefusedWithoutAnOpenQuestion()
    {
        var h = new Harness();
        var api = h.Api();
        Assert.Equal("no run for T1 yet", (await Assert.ThrowsAsync<TeamException>(() => api.AnswerAsync("T1", null, "x", default))).Message);
        await h.RunAsync();
        Assert.Equal("T1 has no open question", (await Assert.ThrowsAsync<TeamException>(() => api.AnswerAsync("T1", null, "x", default))).Message);
        Assert.Equal("no task T9 on the board", (await Assert.ThrowsAsync<TeamException>(() => api.AnswerAsync("T9", null, "x", default))).Message);
    }

    [Fact]
    public async Task WithSeveralBlockedJobsYouNameOne()
    {
        var h = new Harness();
        h.Agents.Develop = (job, _, _) => job.Answer is null ? new DevBlocked("why?") : new DevDone();
        await h.RunAsync();
        var api = h.Api();
        var e = await Assert.ThrowsAsync<TeamException>(() => api.AnswerAsync("T1", null, "x", default));
        Assert.Equal("T1 has several blocked jobs (s1, s2): name one: team answer T1 s1 \"…\"", e.Message);
        Assert.Equal("T1 has no blocked job s4", (await Assert.ThrowsAsync<TeamException>(() => api.AnswerAsync("T1", "s4", "x", default))).Message);
        Assert.Equal("s2", (await api.AnswerAsync("T1", "s2", "x", default)).Job);
    }
}

public class SilentAgentTests
{
    [Fact]
    public async Task TwoSilentAgentsInARowFailTheRunWithNothingBlocked()
    {
        var h = new Harness();
        h.Agents.Develop = (_, _, _) => new DevSilent();
        h.Agents.DevelopDelay = TimeSpan.FromMilliseconds(10);
        var outcome = await h.RunAsync();
        var failed = Assert.IsType<FailedOutcome>(outcome);
        Assert.StartsWith("agents aren't producing anything: usage limit or login?", failed.Message, StringComparison.Ordinal);
        Assert.True(outcome.StopsAll);
        Assert.DoesNotContain(h.State().Subtasks, s => s.Status == SubtaskState.Blocked);
        Assert.Null(h.State().Blocked);
        Assert.Equal(TaskState.InProgress, h.Board.Get("T1").Status);
    }

    [Fact]
    public async Task OneSilentAgentOnlyBlocksItsJob()
    {
        var h = new Harness();
        h.Agents.Develop = (job, _, _) => job.Name == "s1" ? new DevSilent() : new DevDone();
        var outcome = await h.RunAsync();
        Assert.IsType<BlockedOutcome>(outcome);
        Assert.Equal(SubtaskState.Blocked, h.Status("s1"));
        Assert.Equal(SubtaskState.Merged, h.Status("s2"));
    }
}

public class TeamApiTests
{
    [Fact]
    public async Task WithoutAnIdTheNextTodoTaskByPriorityRuns()
    {
        var h = new Harness();
        h.Board.With("T2", "urgent", priority: 1).With("T3", "later", priority: 5);
        var result = await h.Api().RunAsync(new RunRequest(Approved: true), default);
        Assert.Equal(["T2"], result.Tasks.Select(t => t.TaskId));
    }

    [Fact]
    public async Task AllSkipsAStartedTaskAndNeverRunsOneTaskTwice()
    {
        var h = new Harness().Resumable(Stage.Building);
        h.Board.Set("T1", TaskState.Todo);   // set back to todo by hand
        h.Board.With("T2", "second");
        h.Board.With("T3", "third");
        h.Git.RemoteBranches.Add("team/t3");   // T3 stops for a reason of its own: --all goes on
        var result = await h.Api().RunAsync(new RunRequest(All: true, Approved: true), default);

        Assert.Equal(["T2", "T3"], result.Tasks.Select(t => t.TaskId));
        Assert.Contains("T1 shows todo on the board, but its run is at building. To start over: team clean T1 --reset", h.Human.Output);
        Assert.Contains("no todo tasks on the board", h.Human.Output);
        Assert.True(result.AnyBlockedOrFailed);
    }

    [Fact]
    public async Task AllStopsWhenTheProblemIsTheRepositorys()
    {
        var h = new Harness();
        h.Board.With("T2", "second");
        h.Git.Base = new BaseBehind(1);
        var result = await h.Api().RunAsync(new RunRequest(All: true, Approved: true), default);
        Assert.Equal(["T1"], result.Tasks.Select(t => t.TaskId));
    }

    [Fact]
    public async Task ARunningTaskIsRefusedOrSkipped()
    {
        var h = new Harness();
        await using var held = await h.Runs.OpenAsync("t1", default);   // another process runs T1
        var e = await Assert.ThrowsAsync<TeamException>(() => h.Api().RunAsync(new RunRequest("T1"), default));
        Assert.Equal("T1 is already running in process 4242", e.Message);

        h.Board.With("T2", "second");
        var result = await h.Api().RunAsync(new RunRequest(Approved: true), default);
        Assert.Equal(["T2"], result.Tasks.Select(t => t.TaskId));
        Assert.Contains("T1 is already running in process 4242", h.Human.Output);
    }

    [Fact]
    public async Task ToolsAndIdentityAreCheckedFirst()
    {
        var h = new Harness();
        h.Runtime.Installed = false;
        Assert.Equal("herdr is not installed", (await Assert.ThrowsAsync<TeamException>(() => h.Api().RunAsync(new RunRequest("T1"), default))).Message);
        h.Runtime.Installed = true;
        h.Git.Identity = false;
        Assert.StartsWith("git has no user.name/user.email", (await Assert.ThrowsAsync<TeamException>(() => h.Api().RunAsync(new RunRequest("T1"), default))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LocalFilesAreKeptOutOfGitAndATrackedBoardIsReported()
    {
        var h = new Harness();
        h.Git.Tracked.Add(".team/tasks.json");
        await h.Api().RunAsync(new RunRequest("T1", Approved: true), default);
        Assert.Equal([".team/io/", ".team/runs/", ".team/tasks.json", ".team/tasks.json.lock", ".team/config.local.sh"], h.Git.Excluded);
        Assert.Contains("git tracks .team/tasks.json; it's a local board. Stop tracking it with: git rm --cached .team/tasks.json", h.Human.Warnings);
    }

    [Fact]
    public async Task CleanResetStartsTheTaskOver()
    {
        var h = new Harness();
        await h.RunAsync();
        h.Git.RemoteBranches.Add("team/t1");
        var result = await h.Api().CleanAsync("T1", reset: true, default);
        Assert.Contains("origin still has team/t1. Close its PR if it has one, then: git push origin --delete team/t1", result.Messages);
        Assert.Contains("T1 reset to todo", result.Messages);
        Assert.Equal(TaskState.Todo, h.Board.Get("T1").Status);
        Assert.Empty(h.Board.Get("T1").Subtasks);
        Assert.False(h.Runs.Has("t1"));
        Assert.Contains("t1", h.Runtime.ClosedGroups);
    }

    [Fact]
    public async Task CleanIsRefusedWhileTheTaskRuns()
    {
        var h = new Harness();
        await using var held = await h.Runs.OpenAsync("t1", default);
        Assert.Equal("T1 is already running in process 4242", (await Assert.ThrowsAsync<TeamException>(() => h.Api().CleanAsync("T1", false, default))).Message);
    }
}
