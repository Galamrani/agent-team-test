using AgentTeam.Adapters.CodeHost.GitHub;
using AgentTeam.Adapters.Runtime.Herdr;
using AgentTeam.Core.Ports;

namespace AgentTeam.Tests.Adapters;

/// <summary>Puts fake programs first on PATH (and sets their state folder) for one test.</summary>
public sealed class FakePrograms : IDisposable
{
    readonly string? _path = Environment.GetEnvironmentVariable("PATH");
    readonly Dictionary<string, string?> _saved = [];

    public FakePrograms(string binDirectory, params (string Key, string? Value)[] environment)
    {
        Environment.SetEnvironmentVariable("PATH", $"{binDirectory}{Path.PathSeparator}{_path}");
        foreach (var (key, value) in environment)
        {
            _saved[key] = Environment.GetEnvironmentVariable(key);
            Environment.SetEnvironmentVariable(key, value);
        }
    }

    public static string SelftestBin
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var bin = Path.Combine(dir.FullName, "tests", "selftest", "fake-bin");
                if (File.Exists(Path.Combine(bin, "herdr"))) return bin;
            }
            throw new InvalidOperationException("tests/selftest/fake-bin not found");
        }
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", _path);
        foreach (var (key, value) in _saved) Environment.SetEnvironmentVariable(key, value);
    }
}

sealed class RecordingWatcher : IWaitWatcher
{
    public List<string> NeedsYou { get; } = [];
    public List<string> Answered { get; } = [];
    public List<string> Unreadable { get; } = [];

    public Task NeedsYouAsync(string agent, string why, CancellationToken ct)
    {
        NeedsYou.Add($"{agent} {why}");
        return Task.CompletedTask;
    }

    void IWaitWatcher.Answered(string agent, TimeSpan waited) => Answered.Add(agent);
    public void StatusUnreadable(string agent, string reply) => Unreadable.Add(agent);
}

public sealed class HerdrRuntimeTests : IDisposable
{
    readonly TempFolder _dir = new();
    readonly FakePrograms _herdr;

    public HerdrRuntimeTests() => _herdr = new FakePrograms(FakePrograms.SelftestBin, ("FAKE_STATE", null), ("HERDR_ENV", "1"), ("FAKE_NO_STATUS_FIELD", null));

    public void Dispose()
    {
        _herdr.Dispose();
        _dir.Dispose();
    }

    string State(string file) => File.ReadAllText(Path.Combine(_dir.Path, "state", file));

    HerdrRuntime Runtime(string scope = "/repo/one")
    {
        Environment.SetEnvironmentVariable("FAKE_STATE", Path.Combine(_dir.Path, "state"));
        return new HerdrRuntime(Path.Combine(_dir.Path, "runs"), new HerdrOptions(BlockPollSeconds: 0), scope);
    }

    AgentSpec Agent(string name) => new(name, "claude", [], _dir.Path, "t1", _dir.Path);

    [Fact]
    public async Task HerdrNamesCarryTheRepositoryPrefixAndTabLabelsDoNot()
    {
        using var runtime = Runtime();
        var start = await runtime.EnsureStartedAsync(Agent("dev-t1-s1"), new RecordingWatcher(), default);
        Assert.Equal(StartResult.Started, start.Result);

        var name = runtime.HerdrName("dev-t1-s1");
        Assert.Matches("^t[0-9a-f]{4}-dev-t1-s1$", name);
        Assert.Equal($"{name} --kind claude --pane w1:t1:p1 --timeout 60000\n", State("starts"));
        Assert.Contains($"tab create --workspace w1 --cwd {_dir.Path} --label dev-t1-s1 --no-focus", State("herdr.log"));
        Assert.Contains($"workspace create --cwd {_dir.Path} --label team t1 --no-focus", State("herdr.log"));
        Assert.Equal("w1\n", File.ReadAllText(Path.Combine(_dir.Path, "runs", "t1", "panes", "task.cur")));

        using var other = Runtime("/repo/two");
        Assert.NotEqual(name, other.HerdrName("dev-t1-s1"));
    }

    [Fact]
    public void LongNamesAreShortenedToHerdrsLimit()
    {
        using var runtime = Runtime();
        var name = runtime.HerdrName("dev-a-very-long-task-s12345678");
        Assert.True(name.Length <= 32, name);
        Assert.Matches("^[a-z][a-z0-9_-]{0,31}$", name);
        Assert.NotEqual(name, runtime.HerdrName("dev-a-very-long-task-s12345679"));
    }

    [Fact]
    public async Task ArgumentsComeAfterADoubleDashOnlyWhenSet()
    {
        using var runtime = Runtime();
        await runtime.EnsureStartedAsync(Agent("plan-t1") with { Arguments = ["--model", "x"] }, new RecordingWatcher(), default);
        Assert.EndsWith(" -- --model x\n", State("starts"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APermissionPromptCallsTheWatcherAndTheTurnStillEnds()
    {
        using var runtime = Runtime();
        var watcher = new RecordingWatcher();
        await runtime.EnsureStartedAsync(Agent("qa-t1-s2"), watcher, default);   // the fake's qa-*-s2 hits a prompt once
        Assert.Equal(TurnEnd.Stopped, await runtime.SendAsync("qa-t1-s2", "hello", TimeSpan.FromMinutes(1), watcher, default));
        Assert.Equal(["qa-t1-s2 is waiting for an answer (permission or question) — open its tab in herdr"], watcher.NeedsYou);
        Assert.Equal(["qa-t1-s2"], watcher.Answered);
    }

    [Fact]
    public async Task AnUnreadableStatusIsReportedAndTreatedAsIdle()
    {
        using var runtime = Runtime();
        var watcher = new RecordingWatcher();
        await runtime.EnsureStartedAsync(Agent("dev-t1-s1"), watcher, default);
        Environment.SetEnvironmentVariable("FAKE_NO_STATUS_FIELD", "1");
        Assert.Equal(TurnEnd.Stopped, await runtime.SendAsync("dev-t1-s1", "hello", TimeSpan.FromMinutes(1), watcher, default));
        Assert.Equal(["dev-t1-s1"], watcher.Unreadable);
    }

    [Fact]
    public async Task ClosingAnAgentClosesItsTabAndAClosedWorkspaceIsReplaced()
    {
        using var runtime = Runtime();
        await runtime.EnsureStartedAsync(Agent("dev-t1-s1"), new RecordingWatcher(), default);
        Assert.True(await runtime.CloseAsync("t1", "dev-t1-s1", default));
        Assert.Contains("tab close w1:t1", State("herdr.log"));

        File.AppendAllText(Path.Combine(_dir.Path, "state", "closed"), "w1\n");   // you close the workspace by hand
        Assert.Equal(StartResult.Started, (await runtime.EnsureStartedAsync(Agent("dev-t1-s2"), new RecordingWatcher(), default)).Result);
        Assert.Equal(2, State("herdr.log").Split('\n').Count(l => l.StartsWith("workspace create", StringComparison.Ordinal)));

        await runtime.CloseGroupAsync("t1", default);
        Assert.Contains("workspace close w2", State("herdr.log"));
        Assert.False(Directory.Exists(Path.Combine(_dir.Path, "runs", "t1", "panes")));
    }

    [Fact]
    public async Task TheCheckSaysInstalledAnsweringAndWhereItRuns()
    {
        using var runtime = Runtime();
        var health = await runtime.CheckAsync(probe: true, default);
        Assert.Equal(("herdr", true, true, (string?)null), (health.Tool, health.Installed, health.Answering, health.Warning));
        Environment.SetEnvironmentVariable("HERDR_ENV", null);
        Assert.Equal("not inside a herdr pane (HERDR_ENV != 1); herdr must be running", (await runtime.CheckAsync(false, default)).Warning);
    }
}

public sealed class GitHubCliTests : IDisposable
{
    readonly TempFolder _dir = new();

    public void Dispose() => _dir.Dispose();

    FakePrograms Gh(string script)
    {
        var bin = _dir.File("bin");
        Directory.CreateDirectory(bin);
        var gh = Path.Combine(bin, "gh");
        File.WriteAllText(gh, "#!/usr/bin/env bash\n" + script);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new FakePrograms(bin);
    }

    static PrDraft Draft => new("main", "team/t1", "Add the thing", "## What and why\n", Draft: true);

    [Fact]
    public async Task ThePrUrlIsTheLastLineAndTheBodyGoesInAFile()
    {
        using var _ = Gh($"printf '%s\\n' \"$@\" > '{_dir.File("args")}'; cat \"${{@: -2:1}}\" > '{_dir.File("body")}' 2>/dev/null; echo creating; echo https://github.com/o/r/pull/7\n");
        var pr = await new GitHubCli(_dir.Path).EnsurePullRequestAsync(Draft, default);
        Assert.Equal("https://github.com/o/r/pull/7", pr.Url);
        var args = File.ReadAllLines(_dir.File("args"));
        Assert.Equal(["pr", "create", "--base", "main", "--head", "team/t1", "--title", "Add the thing", "--body-file"], args[..9]);
        Assert.Equal("--draft", args[^1]);
    }

    [Fact]
    public async Task AnOpenPrForTheBranchIsReused()
    {
        using var _ = Gh("""
            case "$1 $2" in
            "pr create") echo 'a pull request for branch "team/t1" into branch "main" already exists:' >&2; echo https://github.com/o/r/pull/3 >&2; exit 1 ;;
            "pr view") [ "$3" = team/t1 ] && echo https://github.com/o/r/pull/3 ;;
            esac
            """);
        Assert.Equal("https://github.com/o/r/pull/3", (await new GitHubCli(_dir.Path).EnsurePullRequestAsync(Draft, default)).Url);
    }

    [Fact]
    public async Task OtherFailuresAreFailures()
    {
        using var _ = Gh("echo 'gh: not logged in' >&2; exit 1\n");
        var pr = await new GitHubCli(_dir.Path).EnsurePullRequestAsync(Draft, default);
        Assert.False(pr.Succeeded);
        Assert.Contains("not logged in", pr.Detail);
    }
}
