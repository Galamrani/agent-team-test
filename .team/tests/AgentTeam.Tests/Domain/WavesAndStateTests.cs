using AgentTeam.Core.Domain;

namespace AgentTeam.Tests.Domain;

public class WavesTests
{
    static SubtaskRun S(string id, SubtaskState status, params string[] deps) => new(id, id, deps, status);

    [Fact]
    public void ReadyMeansTodoWithEveryDependencyMergedInPlanOrder()
    {
        var subtasks = new[] { S("s1", SubtaskState.Merged), S("s2", SubtaskState.Todo, "s1"), S("s3", SubtaskState.Todo), S("s4", SubtaskState.Todo, "s3") };
        Assert.Equal(["s2", "s3"], Waves.Ready(subtasks));
        Assert.Equal(["s2", "s3", "s4"], Waves.Pending(subtasks));
    }

    [Fact]
    public void AWaveIsAtMostMaxParallel()
    {
        var subtasks = new[] { S("s1", SubtaskState.Todo), S("s2", SubtaskState.Todo), S("s3", SubtaskState.Todo) };
        Assert.Equal(["s1", "s2"], Waves.Next(subtasks, 2));
        Assert.Equal(["s1"], Waves.Next(subtasks, 0));   // below 1 counts as 1
    }

    [Fact]
    public void WorkThatWaitsOnABlockedSubtaskIsNeverReady()
    {
        var subtasks = new[] { S("s1", SubtaskState.Blocked), S("s2", SubtaskState.Merged), S("s3", SubtaskState.Todo, "s1", "s2") };
        Assert.Empty(Waves.Ready(subtasks));
        Assert.Equal(["s1", "s3"], Waves.Pending(subtasks));
    }

    [Fact]
    public void NothingPendingWhenEverythingIsMerged() =>
        Assert.Empty(Waves.Pending([S("s1", SubtaskState.Merged)]));
}

public class RunStateTests
{
    static RunState State(Stage stage = Stage.Planning, params SubtaskRun[] subtasks) =>
        new() { TaskId = "T1", BaseBranch = "main", IntegrationBranch = "team/t1", Stage = stage, Subtasks = subtasks };

    [Theory]
    [InlineData(Stage.Planning, TaskState.Planning)]
    [InlineData(Stage.AwaitingApproval, TaskState.Planned)]
    [InlineData(Stage.Building, TaskState.InProgress)]
    [InlineData(Stage.Reviewing, TaskState.Review)]
    [InlineData(Stage.Publishing, TaskState.Approved)]
    [InlineData(Stage.Done, TaskState.PrOpen)]
    public void EachStageShowsItsBoardStatus(Stage stage, TaskState status) => Assert.Equal(status, State(stage).BoardStatus);

    [Fact]
    public void BlockedIsAFlagOnAnyStage() =>
        Assert.Equal(TaskState.Blocked, (State(Stage.Reviewing) with { Blocked = new BlockedFlag("why", null) }).BoardStatus);

    [Fact]
    public void TheBoardGetsACopy()
    {
        var progress = (State(Stage.Building, new SubtaskRun("s1", "first", [], SubtaskState.Qa)) with { PrUrl = null }).ToProgress();
        Assert.Equal(TaskState.InProgress, progress.Status);
        Assert.Equal("team/t1", progress.Branch);
        Assert.Equal(SubtaskState.Qa, Assert.Single(progress.Subtasks).Status);
    }

    [Fact]
    public void APlanReplacesTheSubtasksOnlyBeforeAnyStarted()
    {
        var plan = new Plan("p", [new PlannedSubtask("s1", "new", "d", ["a"], [], [])]);
        Assert.Equal("new", State(Stage.Planning, new SubtaskRun("s1", "old", [], SubtaskState.Todo)).WithPlan(plan).Subtasks[0].Title);
        Assert.Equal("old", State(Stage.Planning, new SubtaskRun("s1", "old", [], SubtaskState.Merged)).WithPlan(plan).Subtasks[0].Title);
    }

    [Fact]
    public void UnmergedSubtasksAreRetriedAndQaLeftoversMarked()
    {
        var state = State(Stage.Building,
            new SubtaskRun("s1", "a", [], SubtaskState.Merged),
            new SubtaskRun("s2", "b", [], SubtaskState.Blocked, BlockedReason: "x", BlockedJob: "s2"),
            new SubtaskRun("s3", "c", [], SubtaskState.Qa),
            new SubtaskRun("s4", "d", [], SubtaskState.Dev)).WithUnmergedReset();
        Assert.Equal([SubtaskState.Merged, SubtaskState.Todo, SubtaskState.Todo, SubtaskState.Todo], state.Subtasks.Select(s => s.Status));
        Assert.Null(state.Subtask("s2").BlockedReason);
        Assert.True(state.Subtask("s3").DiscardLeftovers);
        Assert.False(state.Subtask("s4").DiscardLeftovers);   // a developer's own unfinished work is never thrown away
    }

    [Fact]
    public void BlockedJobsAreThePlannerOrTheBlockedJobs()
    {
        Assert.Equal(["plan"], (State() with { Blocked = new BlockedFlag("q", "plan") }).BlockedJobs());
        var state = State(Stage.Building,
            new SubtaskRun("s1", "a", [], SubtaskState.Blocked, BlockedJob: "s1m"),
            new SubtaskRun("s2", "b", [], SubtaskState.Blocked)) with { Blocked = new BlockedFlag("x", null) };
        Assert.Equal(["s1m", "s2"], state.BlockedJobs());
        Assert.Equal(["fix1"], (State(Stage.Reviewing) with { Blocked = new BlockedFlag("x", "fix1") }).BlockedJobs());
    }

    [Fact]
    public void AnAnswerReachesTheAgentThatAsked()
    {
        var now = DateTime.UtcNow;
        var state = State() with { Answers = [new Answer("s1m", "merge both", now, false), new Answer("fix1", "keep it", now, false), new Answer("s2", "old", now, true)] };
        Assert.Equal("merge both", Assert.Single(state.AnswersFor("s1")).Text);   // s1 and s1m share dev-<t>-s1
        Assert.Equal("keep it", Assert.Single(state.AnswersFor("fix2")).Text);    // every fix job shares dev-<t>-fix
        Assert.Empty(state.AnswersFor("s2"));                                     // already delivered
        Assert.Empty(state.WithAnswersDelivered("s1").AnswersFor("s1m"));
    }
}
