using AgentTeam.Adapters.Board.JsonFile;
using AgentTeam.Adapters.RunStore.Files;
using AgentTeam.Adapters.Shell;
using AgentTeam.Adapters.SourceControl.Git;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;
using AgentTeam.Tests.Adapters;
using AgentTeam.Tests.Fakes;

namespace AgentTeam.Tests.Contracts;

// Each port has one abstract test class, run against its fake and its real adapter: a workflow test is only as
// good as its fakes. A new adapter (JiraBoard) gets the same tests by adding one subclass.

public abstract class BoardContract
{
    protected abstract ITaskBoard Board { get; }

    [Fact]
    public async Task AddedTasksGetTheNextIdAndAreFound()
    {
        var first = await Board.AddAsync(new NewTask("first", "why"), default);
        var second = await Board.AddAsync(new NewTask("second", null), default);
        Assert.Equal(("T1", 1, TaskState.Todo), (first.Id, first.Priority, first.Status));
        Assert.Equal(("T2", 2), (second.Id, second.Priority));
        Assert.Equal("first", (await Board.FindAsync("T1", default))!.Title);
        Assert.Null(await Board.FindAsync("T9", default));
        Assert.Equal(["T1", "T2"], (await Board.ListAsync(default)).Select(t => t.Id));
    }

    [Fact]
    public async Task ProgressIsWrittenAndAResetClearsIt()
    {
        await Board.AddAsync(new NewTask("first", "why"), default);
        await Board.SaveProgressAsync("T1", new TaskProgress(TaskState.PrOpen, "team/t1", "https://pr/1", [new SubtaskView("s1", "a", ["s0"], SubtaskState.Merged)]), default);
        var task = (await Board.FindAsync("T1", default))!;
        Assert.Equal((TaskState.PrOpen, "team/t1", "https://pr/1"), (task.Status, task.Branch, task.PullRequest));
        Assert.Equal(new[] { ("s1", SubtaskState.Merged) }, task.Subtasks.Select(s => (s.Id, s.Status)));
        Assert.Equal(["s0"], task.Subtasks[0].DependsOn);

        await Board.SaveProgressAsync("T1", TaskProgress.Reset, default);
        task = (await Board.FindAsync("T1", default))!;
        Assert.Equal((TaskState.Todo, (string?)null, (string?)null, 0), (task.Status, task.Branch, task.PullRequest, task.Subtasks.Count));
        await Board.SaveProgressAsync("T9", TaskProgress.Reset, default);   // not on the board: left alone
    }
}

public sealed class InMemoryBoardContract : BoardContract
{
    protected override ITaskBoard Board { get; } = new InMemoryBoard();
}

public sealed class JsonFileBoardContract : BoardContract, IDisposable
{
    readonly TempFolder _dir = new();
    readonly JsonFileBoard _board;

    public JsonFileBoardContract() => _board = new JsonFileBoard(_dir.File("tasks.json"));

    protected override ITaskBoard Board => _board;

    public void Dispose()
    {
        _board.Dispose();
        _dir.Dispose();
    }
}

public abstract class RunStoreContract
{
    protected abstract IRunStore Store { get; }

    [Fact]
    public async Task AFolderIsHeldByOneOwnerAtATime()
    {
        var folder = await Store.OpenAsync("t1", default);
        await Assert.ThrowsAsync<TaskBusyException>(() => Store.OpenAsync("t1", default));
        await folder.DisposeAsync();
        await (await Store.OpenAsync("t1", default)).DisposeAsync();
    }

    [Fact]
    public async Task StateAndPlanSurviveReopening()
    {
        await using (var folder = await Store.OpenAsync("t1", default))
        {
            Assert.Null(await folder.LoadStateAsync(default));
            await folder.SaveStateAsync(new RunState { TaskId = "T1", BaseBranch = "main", IntegrationBranch = "team/t1", Stage = Stage.Reviewing }, default);
            await folder.SavePlanAsync("{\"subtasks\":[]}", default);
            Assert.Equal(".team/runs/t1", folder.Location);
        }
        await using (var folder = await Store.OpenAsync("t1", default))
        {
            Assert.Equal(Stage.Reviewing, (await folder.LoadStateAsync(default))!.Stage);
            Assert.Equal("{\"subtasks\":[]}", await folder.LoadPlanAsync(default));
            await folder.SetPlanAsideAsync("{}", default);
            Assert.Null(await folder.LoadPlanAsync(default));
        }
        await Store.DeleteAsync("t1", default);
        await using var fresh = await Store.OpenAsync("t1", default);
        Assert.Null(await fresh.LoadStateAsync(default));
    }
}

public sealed class InMemoryRunStoreContract : RunStoreContract
{
    protected override IRunStore Store { get; } = new InMemoryRunStore();
}

public sealed class FileRunStoreContract : RunStoreContract, IDisposable
{
    readonly TempFolder _dir = new();

    protected override IRunStore Store => new FileRunStore(_dir.Path, ".team/runs");

    public void Dispose() => _dir.Dispose();
}

public abstract class ShellContract
{
    protected abstract IShell Shell { get; }

    [Fact]
    public async Task PassingAndFailingCommands()
    {
        var directory = Path.GetTempPath();
        Assert.Equal(ShellEnd.Passed, (await Shell.RunAsync("true", directory, TimeSpan.FromSeconds(30), default)).End);
        Assert.Equal(ShellEnd.Failed, (await Shell.RunAsync("exit 1", directory, TimeSpan.FromSeconds(30), default)).End);
    }
}

public sealed class FakeShellContract : ShellContract
{
    protected override IShell Shell { get; } = new FakeShell { Script = (command, _) => command == "exit 1" ? ShellEnd.Failed : ShellEnd.Passed };
}

public sealed class BashShellContract : ShellContract
{
    protected override IShell Shell { get; } = new BashShell();
}

public abstract class SourceControlContract
{
    protected abstract Task<ISourceControl> GitAsync();

    [Fact]
    public async Task AWorktreeIsMadeOnce()
    {
        var git = await GitAsync();
        Assert.True((await git.EnsureWorktreeAsync("team/t1", "main", default)).Created);
        var again = await git.EnsureWorktreeAsync("team/t1", "main", default);
        Assert.False(again.Created);
        Assert.Equal("team/t1", again.Branch);
        Assert.Equal("t1", again.Name);
        Assert.True((await git.FindBranchAsync("team/t1", default)).HasFlag(BranchPlaces.Local));
        Assert.True(await again.IsOnBranchAsync(default));
    }

    [Fact]
    public async Task CleanTakesExactNamesAndKeepsTheIntegrationBranch()
    {
        var git = await GitAsync();
        foreach (var branch in new[] { "team/api", "team/api-s1", "team/api-v2" }) await git.EnsureWorktreeAsync(branch, "main", default);
        var removed = await git.RemoveTaskAsync("api", keepIntegrationBranch: true, default);
        Assert.Equal(["api", "api-s1"], removed.Select(p => p.Split('/')[^1]).Order());
        Assert.Equal(BranchPlaces.Local, await git.FindBranchAsync("team/api", default) & BranchPlaces.Local);
        Assert.Equal(BranchPlaces.None, await git.FindBranchAsync("team/api-s1", default) & BranchPlaces.Local);
        Assert.Equal(BranchPlaces.Local, await git.FindBranchAsync("team/api-v2", default) & BranchPlaces.Local);
    }

    [Fact]
    public async Task APushedBranchIsOnTheRemote()
    {
        var git = await GitAsync();
        await git.EnsureWorktreeAsync("team/t1", "main", default);
        Assert.True((await git.PushAsync("team/t1", default)).Succeeded);
        Assert.True((await git.FindBranchAsync("team/t1", default)).HasFlag(BranchPlaces.Remote));
    }
}

public sealed class FakeSourceControlContract : SourceControlContract
{
    protected override Task<ISourceControl> GitAsync() => Task.FromResult<ISourceControl>(new FakeSourceControl());
}

public sealed class GitSourceControlContract : SourceControlContract, IDisposable
{
    readonly TempRepo _repo = new();

    protected override async Task<ISourceControl> GitAsync() => await GitSourceControl.OpenAsync(_repo.TeamDirectory, "", "origin", default);

    public void Dispose() => _repo.Dispose();
}
