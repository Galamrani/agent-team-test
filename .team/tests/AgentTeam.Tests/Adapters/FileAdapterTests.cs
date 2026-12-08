using AgentTeam.Adapters.Board.JsonFile;
using AgentTeam.Adapters.Config;
using AgentTeam.Adapters.RunStore.Files;
using AgentTeam.Adapters.Shell;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Tests.Adapters;

public sealed class TempFolder : IDisposable
{
    public TempFolder() => Directory.CreateDirectory(Path);
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "agent-team-tests", Guid.NewGuid().ToString("N")[..12]);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() => Directory.Delete(Path, recursive: true);
}

public sealed class JsonFileBoardTests : IDisposable
{
    readonly TempFolder _dir = new();
    string Board => _dir.File("tasks.json");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task TheFormatIsKeptByteForByte()
    {
        using var board = new JsonFileBoard(Board);
        await board.AddAsync(new NewTask("Add a \"health\" endpoint — ünïcode", "Why"), default);
        await board.SaveProgressAsync("T1", new TaskProgress(TaskState.PrOpen, "team/t1", "https://github.com/org/repo/pull/7",
            [new SubtaskView("s1", "Route and handler", ["s0"], SubtaskState.Merged)]), default);
        Assert.Equal("""
            {
              "tasks": [
                {
                  "id": "T1",
                  "title": "Add a \"health\" endpoint — ünïcode",
                  "description": "Why",
                  "acceptance": [],
                  "priority": 1,
                  "status": "pr_open",
                  "subtasks": [
                    {
                      "id": "s1",
                      "title": "Route and handler",
                      "depends_on": [
                        "s0"
                      ],
                      "status": "merged"
                    }
                  ],
                  "branch": "team/t1",
                  "pr": "https://github.com/org/repo/pull/7"
                }
              ]
            }

            """, File.ReadAllText(Board));
    }

    [Fact]
    public async Task UnknownFieldsAreKept()
    {
        File.WriteAllText(Board, """
            {"owner":"me","tasks":[{"id":"T1","title":"t","description":null,"acceptance":["a"],"priority":null,"status":"todo",
              "subtasks":[{"id":"s1","title":"x","depends_on":[],"status":"todo","points":3}],"branch":null,"pr":null,"labels":["api"]}]}
            """);
        using var board = new JsonFileBoard(Board);
        await board.SaveProgressAsync("T1", new TaskProgress(TaskState.InProgress, "team/t1", null, [new SubtaskView("s1", "x", [], SubtaskState.Dev)]), default);
        var text = File.ReadAllText(Board);
        Assert.Contains("\"owner\": \"me\"", text);
        Assert.Contains("\"labels\": [", text);
        Assert.Contains("\"points\": 3", text);
        Assert.Contains("\"description\": null", text);
        Assert.Contains("\"pr\": null", text);
        var task = (await board.FindAsync("T1", default))!;
        Assert.Null(task.Priority);
        Assert.Equal(TaskState.InProgress, task.Status);
    }

    [Fact]
    public async Task IdsArePickedByTheBoard()
    {
        File.WriteAllText(Board, """{"tasks":[{"id":"T7","title":"a"},{"id":"PROJ-9","title":"b"},{"id":"T2x","title":"c"}]}""");
        using var board = new JsonFileBoard(Board);
        var added = await board.AddAsync(new NewTask("next", null), default);
        Assert.Equal("T8", added.Id);
        Assert.Equal(4, added.Priority);
        Assert.Equal("", added.Description);
    }

    [Fact]
    public async Task AMissingFileIsAnEmptyBoardAndABrokenOneAnError()
    {
        using var board = new JsonFileBoard(Board);
        Assert.Empty(await board.ListAsync(default));
        File.WriteAllText(Board, "{ not json");
        var e = await Assert.ThrowsAsync<TeamException>(() => board.ListAsync(default));
        Assert.StartsWith($"cannot read {Board}: ", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoWritersNeverLoseEachOthersChanges()
    {
        using var a = new JsonFileBoard(Board);
        using var b = new JsonFileBoard(Board);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? a : b).AddAsync(new NewTask($"task {i}", null), default)));
        var tasks = await a.ListAsync(default);
        Assert.Equal(20, tasks.Count);
        Assert.Equal(20, tasks.Select(t => t.Id).Distinct().Count());
    }
}

public sealed class FileRunStoreTests : IDisposable
{
    readonly TempFolder _dir = new();
    FileRunStore Store => new(_dir.Path, ".team/runs");

    public void Dispose() => _dir.Dispose();

    static RunState State => new() { TaskId = "T1", BaseBranch = "main", IntegrationBranch = "team/t1", Answers = [new Answer("s2", "v2 only", new DateTime(2026, 12, 2, 10, 31, 0, DateTimeKind.Utc), false)] };

    [Fact]
    public async Task OneProcessPerTask()
    {
        await using var first = await Store.OpenAsync("t1", default);
        var busy = await Assert.ThrowsAsync<TaskBusyException>(() => Store.OpenAsync("t1", default));
        Assert.Equal(Environment.ProcessId, busy.ProcessId);
        await using var other = await Store.OpenAsync("t2", default);   // another task is fine
    }

    [Fact]
    public async Task TheLockGoesWithTheHolder()
    {
        var first = await Store.OpenAsync("t1", default);
        await first.DisposeAsync();
        await using var again = await Store.OpenAsync("t1", default);
    }

    [Fact]
    public async Task StateIsSavedAsSnakeCaseJsonWithAVersion()
    {
        await using var folder = await Store.OpenAsync("t1", default);
        Assert.Null(await folder.LoadStateAsync(default));
        await folder.SaveStateAsync(State with { Stage = Stage.AwaitingApproval, Blocked = new BlockedFlag("why", "s2") }, default);
        var text = File.ReadAllText(_dir.File("t1/state.json"));
        Assert.Contains("\"version\": 1", text);
        Assert.Contains("\"stage\": \"awaiting_approval\"", text);
        Assert.Contains("\"saved_at\": \"2026-12-02T10:31:00Z\"", text);
        var loaded = await folder.LoadStateAsync(default);
        Assert.Equal(Stage.AwaitingApproval, loaded!.Stage);
        Assert.Equal("s2", loaded.Blocked!.Job);
        Assert.Equal("v2 only", Assert.Single(loaded.Answers).Text);
        Assert.Equal(".team/runs/t1", folder.Location);
    }

    [Fact]
    public async Task ANewerStateIsRefused()
    {
        await using var folder = await Store.OpenAsync("t1", default);
        File.WriteAllText(_dir.File("t1/state.json"), """{"version":2,"task_id":"T1"}""");
        var e = await Assert.ThrowsAsync<UnknownStateVersionException>(() => folder.LoadStateAsync(default));
        Assert.Equal(2, e.Version);
        Assert.Equal(".team/runs/t1/state.json", e.File);
    }

    [Fact]
    public async Task EarlierAttemptsAreKept()
    {
        await using var folder = await Store.OpenAsync("t1", default);
        await folder.SaveReportAsync("s1-qa-r1.md", "attempt 1", default);
        await folder.SaveLogAsync("baseline.log", "ok", default);
        await folder.KeepAttemptAsync(1, default);
        await folder.SaveReportAsync("s1-qa-r1.md", "attempt 2", default);
        Assert.Equal("attempt 1", File.ReadAllText(_dir.File("t1/attempts/1/reports/s1-qa-r1.md")));
        Assert.Equal("ok", File.ReadAllText(_dir.File("t1/attempts/1/logs/baseline.log")));
        Assert.Equal("attempt 2", File.ReadAllText(_dir.File("t1/reports/s1-qa-r1.md")));
    }

    [Fact]
    public async Task APlanWithQuestionsIsSetAside()
    {
        await using var folder = await Store.OpenAsync("t1", default);
        await folder.SavePlanAsync("{}", default);
        Assert.Equal("{}", await folder.LoadPlanAsync(default));
        await folder.SetPlanAsideAsync("{\"q\":1}", default);
        Assert.Null(await folder.LoadPlanAsync(default));
        Assert.Equal("{\"q\":1}", File.ReadAllText(_dir.File("t1/plan.blocked.json")));
    }
}

public sealed class BashShellTests : IDisposable
{
    readonly TempFolder _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task PassesFailsAndKeepsBothStreams()
    {
        var shell = new BashShell();
        var passed = await shell.RunAsync("echo out; echo err >&2; echo \"ci=$CI\"", _dir.Path, TimeSpan.FromSeconds(30), default);
        Assert.Equal(ShellEnd.Passed, passed.End);
        Assert.Equal("out\nerr\nci=true\n", passed.Output);
        Assert.Equal(ShellEnd.Failed, (await shell.RunAsync("exit 3", _dir.Path, TimeSpan.FromSeconds(30), default)).End);
    }

    [Fact]
    public async Task ACommandThatAsksGetsEndOfInput()
    {
        var result = await new BashShell().RunAsync("read answer; echo \"got:$answer\"", _dir.Path, TimeSpan.FromSeconds(30), default);
        Assert.Equal("got:\n", result.Output);
    }

    [Fact]
    public async Task AHangingCommandIsKilledAtItsLimitWithItsChildren()
    {
        var pidFile = _dir.File("child.pid");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await new BashShell().RunAsync($"sleep 60 & echo $! > '{pidFile}'; echo started; wait", _dir.Path, TimeSpan.FromSeconds(1), default);
        Assert.Equal(ShellEnd.TimedOut, result.End);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"took {clock.Elapsed}");
        Assert.Contains("started", result.Output);
        var child = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        await Task.Delay(200);
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(child));
    }
}

public sealed class ConfigShTests : IDisposable
{
    readonly TempFolder _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task TheLastLayerThatSetsAKeyWins()
    {
        File.WriteAllText(_dir.File("config.sh"), """
            # comment
            TEST_CMD='npm test'; SETUP_CMD="npm ci"
            DEV_ARGS="--permission-mode acceptEdits"
            MAX_PARALLEL=0
            MAX_QA_ROUNDS=lots
            JIRA_URL="https://jira.example.com/$TEST_CMD"
            JIRA_TOKEN=abc
            NOTIFY_CMD="team"
            """);
        File.WriteAllText(_dir.File("config.local.sh"), "SETUP_CMD=\"uv sync\"\nNOTIFY_CMD=\"terminal-notifier -message\"\nMY_TOKEN=x\n");
        var config = await ConfigSh.LoadAsync(_dir.Path, default);
        var withEnvironment = new ConfigSh(
            new Dictionary<string, string> { ["TEST_CMD"] = config.Get("TEST_CMD", ""), ["NOTIFY_CMD"] = config.Get("NOTIFY_CMD", "") },
            config.SetByConfigSh, key => key == "NOTIFY_CMD" ? "from the environment" : null);

        Assert.Equal("npm test", config.Get("TEST_CMD"));
        Assert.Equal("uv sync", config.Get("SETUP_CMD"));                          // config.local.sh overrides config.sh
        Assert.Equal("from the environment", withEnvironment.Get("NOTIFY_CMD"));   // the environment overrides both
        Assert.Equal("https://jira.example.com/npm test", config.Get("JIRA_URL")); // every variable, evaluated by bash
        var settings = config.ToSettings(".team");
        Assert.Equal(["--permission-mode", "acceptEdits"], settings.Roles.Developer.ArgumentList);
        Assert.Equal(1, settings.Limits.MaxParallel);                               // below 1 counts as 1
        Assert.Equal(3, settings.Limits.MaxQaRounds);                               // doesn't parse: the default
        Assert.Equal(["JIRA_TOKEN"], settings.SecretsInConfigSh);                   // config.local.sh may hold secrets
        Assert.Equal("claude", settings.Roles.Planner.Kind);
    }

    [Fact]
    public async Task ABrokenFileIsAnError()
    {
        File.WriteAllText(_dir.File("config.sh"), "TEST_CMD='unclosed\n");
        var e = await Assert.ThrowsAsync<TeamException>(() => ConfigSh.LoadAsync(_dir.Path, default));
        Assert.StartsWith($"could not read {_dir.File("config.sh")}: ", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoFilesMeanTheDefaults()
    {
        var settings = (await ConfigSh.LoadAsync(_dir.Path, default)).ToSettings(".team");
        Assert.Equal(Settings.Defaults().Limits, settings.Limits);
        Assert.True(settings.Gates.ApprovePlan);
        Assert.Equal("origin", settings.Gates.Remote);
        Assert.Equal(["AGENTS.md", "CLAUDE.md", "CONTRIBUTING.md"], settings.Project.Guidelines);
    }
}
