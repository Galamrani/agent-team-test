using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;
using AgentTeam.Tests.Fakes;

namespace AgentTeam.Tests.Workflow;

public class HappyPathTests
{
    [Fact]
    public async Task ARunGoesFromTheBoardToAPullRequest()
    {
        var h = new Harness();
        var outcome = await h.RunAsync();

        Assert.IsType<DoneOutcome>(outcome);
        var task = h.Board.Get("T1");
        Assert.Equal(TaskState.PrOpen, task.Status);
        Assert.Equal("https://example.com/pr/1", task.PullRequest);
        Assert.All(task.Subtasks, s => Assert.Equal(SubtaskState.Merged, s.Status));
        Assert.Contains("wave: s1 s2", h.Human.Output);
        Assert.Contains("wave: s3", h.Human.Output);
        Assert.Equal(Stage.Done, h.State().Stage);
        Assert.Equal(["team/t1"], h.Git.Pushes);
        var pr = Assert.Single(h.Host.Requests);
        Assert.Equal(("main", "team/t1", "Add the thing"), (pr.BaseBranch, pr.HeadBranch, pr.Title));
        Assert.Equal("## What and why\nbecause\n", h.Folder().Reports["pr-body.md"]);
        Assert.Contains("T1 done: PR https://example.com/pr/1", h.Human.Output);
    }

    [Fact]
    public async Task MergedSubtasksLoseTheirAgentsAndWorktrees()
    {
        var h = new Harness();
        await h.RunAsync();
        Assert.Contains("dev-t1-s1", h.Agents.Released);
        Assert.Contains("qa-t1-s1", h.Agents.Released);
        Assert.Contains("plan-t1", h.Agents.Released);
        Assert.Contains("rev-t1", h.Agents.Released);
        Assert.True(h.Worktree("team/t1-s1").Removed);
        Assert.Contains("team/t1-s1", h.Git.LocalBranches);   // the branch stays until team clean
        Assert.Equal(["Merge s1: first", "Merge s2: second", "Merge s3: third"], h.Worktree("team/t1").Merged);
    }

    [Fact]
    public async Task WithoutYesTheRunPausesForYourOk()
    {
        var h = new Harness();
        var outcome = await h.RunAsync(approved: false);
        Assert.IsType<PausedOutcome>(outcome);
        Assert.Equal(TaskState.Planned, h.Board.Get("T1").Status);
        Assert.Equal(3, h.Board.Get("T1").Subtasks.Count);
        Assert.Contains("stopped for plan review. Edit .team/runs/t1/plan.json if you like, then: team run T1 --yes", h.Human.Output);

        h.Human.Approve = true;   // you say y at a terminal
        Assert.IsType<DoneOutcome>(await h.RunAsync(approved: false));
        Assert.Equal(1, h.Agents.Count("plan"));
    }

    [Fact]
    public async Task TwoLoopsFinishingAtOnceBothLandInStateJson()
    {
        var h = new Harness { Settings = new Harness().Settings with { Limits = new Core.Limits { MaxParallel = 3 } } };
        h.Agents.Plan = _ => ScriptedAgents.Planned("""
            {"subtasks":[{"id":"s1","title":"a","description":"d","acceptance":["a"]},
                         {"id":"s2","title":"b","description":"d","acceptance":["a"]},
                         {"id":"s3","title":"c","description":"d","acceptance":["a"]}]}
            """);
        h.Agents.DevelopDelay = TimeSpan.FromMilliseconds(20);
        Assert.IsType<DoneOutcome>(await h.RunAsync());   // the fake folder throws on two saves at once
        Assert.Contains("wave: s1 s2 s3", h.Human.Output);
        Assert.All(h.State().Subtasks, s => Assert.Equal(SubtaskState.Merged, s.Status));
    }

    [Fact]
    public async Task AFailedBoardWriteIsAWarningAndTheNextSaveRepairsIt()
    {
        var h = new Harness();
        h.Board.FailingWrites = 3;
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Contains("could not update the board", h.Human.Output);
        Assert.Equal(TaskState.PrOpen, h.Board.Get("T1").Status);
    }
}

public class DevQaLoopTests
{
    [Fact]
    public async Task QaFailingTwiceThenPassing()
    {
        var h = new Harness();
        h.Agents.Test = (job, round, _) => job.Name == "s1" && round < 3 ? new QaFail(new Report($"s1-qa-r{round}.md", "VERDICT: FAIL")) : new QaPass();
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Contains("[t1/s1] QA FAIL (round 1) → back to dev", h.Human.Output);
        Assert.Contains("[t1/s1] QA FAIL (round 2) → back to dev", h.Human.Output);
        Assert.Contains("[t1/s1] QA PASS (round 3)", h.Human.Output);
        var feedback = h.Agents.DevJobs.Zip(h.Agents.Feedbacks).Where(p => p.First.Name == "s1").Select(p => p.Second).ToList();
        Assert.Null(feedback[0]);
        Assert.Equal("s1-qa-r1.md", Assert.IsType<QaReported>(feedback[1]).Report.File);
    }

    [Fact]
    public async Task ATestRunThatFailsGoesBackToTheDeveloperWithItsOutput()
    {
        var h = new Harness();
        var gateRuns = 0;
        h.Shell.Script = (command, directory) => directory.EndsWith("t1-s2", StringComparison.Ordinal) && gateRuns++ == 0 ? ShellEnd.Failed : ShellEnd.Passed;
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Contains("[t1/s2] test gate FAILED → back to dev", h.Human.Output);
        var feedback = h.Agents.DevJobs.Zip(h.Agents.Feedbacks).Where(p => p.First.Name == "s2").Select(p => p.Second).ToList();
        Assert.Equal(1, Assert.IsType<TestsFailed>(feedback[1]).Round);
        Assert.True(h.Worktree("team/t1-s2").Restores > 0);   // test leftovers are thrown away
    }

    [Fact]
    public async Task ASubtaskThatNeverPassesBlocksAndItsDependentNeverStarts()
    {
        var h = new Harness();
        h.Agents.Test = (job, round, _) => job.Name == "s1" ? new QaFail(new Report($"s1-qa-r{round}.md", "x")) : new QaPass();
        var outcome = await h.RunAsync();

        var blocked = Assert.IsType<BlockedOutcome>(outcome);
        Assert.Contains("cannot continue: subtasks s1 s3", blocked.Message);
        Assert.Contains(h.Human.Alerts, a => a.StartsWith("s1 did not pass after 3 dev/QA rounds", StringComparison.Ordinal));
        Assert.Equal(SubtaskState.Blocked, h.Status("s1"));
        Assert.Equal(SubtaskState.Merged, h.Status("s2"));   // the healthy sibling still merged
        Assert.Equal(SubtaskState.Todo, h.Status("s3"));
        Assert.Equal(TaskState.Blocked, h.Board.Get("T1").Status);
        Assert.Empty(h.Host.Requests);
    }

    [Fact]
    public async Task NoChangeGoesThroughTheGateAndQa()
    {
        var h = new Harness();
        h.Agents.Develop = (job, _, _) => job.Name == "s2" ? new DevNoChange("s1 already did it") : new DevDone();
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Contains(("s2", 1, "s1 already did it"), h.Agents.Tests);
        Assert.Contains(h.Shell.Runs, r => r.Directory.EndsWith("t1-s2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnExceptionInOneSubtaskBlocksOnlyIt()
    {
        var h = new Harness();
        h.Agents.Develop = (job, _, _) => job.Name == "s1" ? throw new IOException("disk full") : new DevDone();
        var outcome = await h.RunAsync();
        Assert.IsType<BlockedOutcome>(outcome);
        Assert.Equal(SubtaskState.Blocked, h.Status("s1"));
        Assert.Equal("unexpected error, see run.log", h.State().Subtask("s1").BlockedReason);
        Assert.Equal(SubtaskState.Merged, h.Status("s2"));
        Assert.Contains("disk full", h.Folder().RunLog.ToString());
    }
}

public class MergeTests
{
    [Fact]
    public async Task AConflictGoesBackToTheDeveloperThenThroughQaAgain()
    {
        var h = new Harness();
        h.Git.Conflicts("team/t1-s2", new MergeConflict(["shared.txt"]));
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Contains("[t1/s2] merge conflict with team/t1 → back to dev", h.Human.Output);
        var fix = h.Agents.DevJobs.Single(j => j.Name == "s2m");
        Assert.IsType<MergeConflictSpec>(fix.Spec);
        Assert.Equal("team/t1", fix.MustContain);
        Assert.Contains("qa s2m r1", h.Agents.Calls);
        Assert.Equal(SubtaskState.Merged, h.Status("s2"));
    }

    [Fact]
    public async Task AMergeFailureThatIsNoConflictBlocksWithGitsMessage()
    {
        var h = new Harness();
        h.Git.Conflicts("team/t1-s1", new MergeFailed("error: Your local changes would be overwritten by merge"));
        var outcome = await h.RunAsync();
        Assert.IsType<BlockedOutcome>(outcome);
        Assert.Contains("Your local changes would be overwritten", h.State().Subtask("s1").BlockedReason);
        Assert.DoesNotContain(h.Agents.DevJobs, j => j.Name == "s1m");   // no developer for a conflict that doesn't exist
    }
}

public class ReviewTests
{
    [Fact]
    public async Task ChangesThenApprove()
    {
        var h = new Harness();
        h.Agents.Review = (_, round) => round == 1 ? new ReviewChanges(new Report("review-r1.md", "VERDICT: CHANGES")) : new ReviewApprove("Title", "Body");
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Contains("reviewer asked for changes → fix round 1", h.Human.Output);
        var fix = h.Agents.DevJobs.Single(j => j.Name == "fix1");
        Assert.Equal("fix", fix.AgentSuffix);
        Assert.Equal("review-r1.md", Assert.IsType<ReviewFixSpec>(fix.Spec).Review.File);
        Assert.Equal(Stage.Done, h.State().Stage);
    }

    [Fact]
    public async Task TheLastRoundsChangesBlockWithoutAFix()
    {
        var h = new Harness();
        h.Agents.Review = (_, round) => new ReviewChanges(new Report($"review-r{round}.md", "VERDICT: CHANGES"));
        var outcome = await h.RunAsync();
        Assert.IsType<BlockedOutcome>(outcome);
        Assert.Equal(3, h.Agents.Count("review"));
        Assert.Equal(["fix1", "fix2"], h.Agents.DevJobs.Where(j => j.Name.StartsWith("fix", StringComparison.Ordinal)).Select(j => j.Name).Distinct());
        Assert.Contains(h.Human.Alerts, a => a.StartsWith("T1 was not approved after 3 review rounds", StringComparison.Ordinal));
        Assert.DoesNotContain("review round", outcome.Message);
    }

    [Fact]
    public async Task TestsFailingOnTheMergedBranchStartAFixFirst()
    {
        var h = new Harness();
        var taskRuns = 0;
        h.Shell.Script = (_, directory) => directory == "/worktrees/t1" && taskRuns++ == 1 ? ShellEnd.Failed : ShellEnd.Passed;
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Contains("tests fail on the merged branch → fix round", h.Human.Output);
        Assert.IsType<IntegrationTestsFailedSpec>(h.Agents.DevJobs.Single(j => j.Name == "fix0").Spec);
    }

    [Fact]
    public async Task AFixThatChangedNothingTellsTheNextReview()
    {
        var h = new Harness();
        h.Agents.Review = (_, round) => round == 1 ? new ReviewChanges(new Report("review-r1.md", "x")) : new ReviewApprove("T", "B");
        h.Agents.Develop = (job, _, _) => job.Name == "fix1" ? new DevNoChange("already handled in s2") : new DevDone();
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Equal("already handled in s2", h.Agents.ReviewJobs[1].NoChangeReason);
    }
}

public class PublishTests
{
    [Fact]
    public async Task AFailedPullRequestIsRetriedWithoutRedoingTheWork()
    {
        var h = new Harness();
        h.Host.Fail = true;
        Assert.IsType<FailedOutcome>(await h.RunAsync());
        Assert.Equal(TaskState.Approved, h.Board.Get("T1").Status);
        var calls = h.Agents.Calls.Count;

        h.Host.Fail = false;
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Equal(calls, h.Agents.Calls.Count);
        Assert.Contains("T1 is already approved — retrying the push and PR only", h.Human.Output);
        Assert.Equal(TaskState.PrOpen, h.Board.Get("T1").Status);
    }

    [Theory]
    [InlineData("open-pr-off", "OPEN_PR=0 — branch team/t1 is ready, not pushed")]
    [InlineData("no-remote", "no git remote 'origin' — branch team/t1 is ready, not pushed")]
    [InlineData("no-gh", "gh is not installed — branch team/t1 is ready, not pushed")]
    public async Task PublishingIsSkippedOnPurpose(string why, string line)
    {
        var h = new Harness();
        if (why == "open-pr-off") h.Settings = h.Settings with { Gates = h.Settings.Gates with { OpenPullRequest = false } };
        if (why == "no-remote") h.Git.Remote = false;
        if (why == "no-gh") h.Host.Installed = false;
        Assert.IsType<DoneOutcome>(await h.RunAsync());
        Assert.Contains(line, h.Human.Output);
        Assert.Equal(TaskState.Approved, h.Board.Get("T1").Status);
        Assert.Equal(Stage.Publishing, h.State().Stage);
    }
}
