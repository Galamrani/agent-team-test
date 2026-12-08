using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AgentTeam.Adapters.Shared;
using AgentTeam.Core.Ports;

namespace AgentTeam.Adapters.Runtime.Herdr;

/// <summary>
/// Agents in herdr tabs (SPEC.md §10). Hides the workspaces and tabs, the start arguments, startup screens, herdr's
/// status words and the waiting rules. It never prints: when you are needed it calls the core's watcher, and the
/// core alerts you. herdr's agent names are unique per server, so every name gets a short repository id in front
/// (dev-t1-s1 → t3f2a-dev-t1-s1); tab labels, alerts and logs keep the short names.
/// </summary>
public sealed partial class HerdrRuntime : IAgentRuntime, IDisposable
{
    static readonly string[] SettledStates = ["idle", "done", "blocked", "unknown"];
    const int WaitSliceMs = 60_000;
    const int UnknownTolerance = 3;
    static readonly TimeSpan StartupScreenWait = TimeSpan.FromMinutes(15);

    readonly HerdrOptions _options;
    readonly HerdrWorkspaces _workspaces;
    readonly string _prefix;

    /// <param name="runsRoot">.team/runs: the adapter keeps its ids in each run folder's panes/.</param>
    /// <param name="scope">The repository root, as git prints it: two clones get different agent names.</param>
    public HerdrRuntime(string runsRoot, HerdrOptions options, string scope)
    {
        _options = options;
        _workspaces = new HerdrWorkspaces(runsRoot);
        _prefix = RepositoryId(scope);
    }

    /// <summary>t + the first 4 hex characters of the SHA-256 of the repository path.</summary>
    public static string RepositoryId(string scope) => "t" + Hash(scope)[..4];

    /// <summary>The name herdr sees. Must match [a-z][a-z0-9_-]{0,31}: a longer one is shortened and given a hash.</summary>
    public string HerdrName(string agent)
    {
        var name = $"{_prefix}-{agent}";
        if (name.Length > 32) name = $"{name[..27]}-{Hash(name)[..4]}";
        return ValidName().IsMatch(name) ? name : $"{_prefix}-{Hash(agent)[..8]}";
    }

    public async Task<Health> CheckAsync(bool probe, CancellationToken ct)
    {
        var installed = ProcessRunner.IsInstalled("herdr");
        var answering = probe && installed ? await HerdrCli.AnswersAsync(ct) : (bool?)null;
        var warning = Environment.GetEnvironmentVariable("HERDR_ENV") == "1"
            ? null
            : "not inside a herdr pane (HERDR_ENV != 1); herdr must be running";
        return new Health("herdr", installed, answering, warning);
    }

    public async Task<AgentStart> EnsureStartedAsync(AgentSpec agent, IWaitWatcher watcher, CancellationToken ct)
    {
        var name = HerdrName(agent.Name);
        if ((await HerdrCli.GetAsync(name, ct)).Succeeded) return new AgentStart(StartResult.Started);

        var (pane, tabDetail) = await _workspaces.OpenTabAsync(agent.Group, agent.GroupDirectory, agent.Name, agent.Directory, ct);
        if (pane is null) return new AgentStart(StartResult.NoWindow, Detail: tabDetail);

        var start = await HerdrCli.StartAsync(name, agent.Kind, agent.Arguments, pane, _options.StartTimeoutMs, ct);
        if (start.Succeeded) return new AgentStart(StartResult.Started, start.Error);

        // It started but sits on a screen herdr does not treat as ready (trust this folder? login?).
        if ((await HerdrCli.GetAsync(name, ct)).Succeeded)
        {
            await watcher.NeedsYouAsync(agent.Name, "opened on a startup screen (trust this folder? login?) — answer it in herdr", ct);
            if (await SettleAsync(name, agent.Name, StartupScreenWait, watcher, ct) == TurnEnd.Stopped)
                return new AgentStart(StartResult.Started, start.Error);
        }
        return new AgentStart(StartResult.Failed, start.Error, start.Error.Trim().Length > 0 ? start.Error : start.Detail);
    }

    public async Task<TurnEnd> SendAsync(string agent, string message, TimeSpan timeout, IWaitWatcher watcher, CancellationToken ct)
    {
        var name = HerdrName(agent);

        // Never type into a busy agent (a resumed run can find one still working on its last turn).
        if ((await HerdrCli.GetAsync(name, ct)).State == AgentState.Working)
        {
            var settled = await SettleAsync(name, agent, timeout, watcher, ct);
            if (settled != TurnEnd.Stopped) return settled;
        }

        while (true)
        {
            var prompt = await HerdrCli.PromptAsync(name, message, ct);
            if (prompt.Succeeded || !prompt.Error.Contains(HerdrCli.BlockedError, StringComparison.Ordinal)) break;

            await watcher.NeedsYouAsync(agent, "is waiting for an answer before it can take new work — open its tab in herdr", ct);
            var unblocked = await HerdrCli.WaitAsync(name, 900_000, ["idle", "done", "working"], ct);
            if (!unblocked.Succeeded) return TurnEnd.StayedBlocked;
        }
        return await SettleAsync(name, agent, timeout, watcher, ct);
    }

    /// <summary>Waits until the agent is ready for input, gone, or out of time. Time blocked waiting for you doesn't count.</summary>
    async Task<TurnEnd> SettleAsync(string name, string agent, TimeSpan limit, IWaitWatcher watcher, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + limit;
        var blockedFor = TimeSpan.Zero;
        var blockedSince = (Stopwatch?)null;
        var unknown = 0;
        while (true)
        {
            var slice = Stopwatch.StartNew();
            var wait = await HerdrCli.WaitAsync(name, WaitSliceMs, SettledStates, ct);
            if (wait.State != AgentState.Blocked && blockedSince is not null)
            {
                watcher.Answered(agent, blockedSince.Elapsed);
                blockedSince = null;
            }
            switch (wait.State)
            {
                case AgentState.Idle or AgentState.Done:
                    return TurnEnd.Stopped;

                case AgentState.Unrecognized:
                    // herdr answered but names its status field differently: let the file checks decide.
                    watcher.StatusUnreadable(agent, wait.Raw);
                    return TurnEnd.Stopped;

                case AgentState.Blocked:
                    if (blockedSince is null)
                    {
                        blockedSince = Stopwatch.StartNew();
                        await watcher.NeedsYouAsync(agent, "is waiting for an answer (permission or question) — open its tab in herdr", ct);
                    }
                    await Task.Delay(_options.BlockPoll, ct);
                    deadline += slice.Elapsed;   // time spent waiting for you does not count
                    blockedFor += slice.Elapsed;
                    if (_options.NeedsYouMaxMinutes > 0 && blockedFor > TimeSpan.FromMinutes(_options.NeedsYouMaxMinutes))
                        return TurnEnd.StayedBlocked;
                    break;

                case AgentState.Unknown:
                    // herdr cannot classify the screen; if it stays that way, go and check the files.
                    if (++unknown >= UnknownTolerance) return TurnEnd.Stopped;
                    await Task.Delay(_options.BlockPoll, ct);
                    break;

                default:
                    if (!(await HerdrCli.GetAsync(name, ct)).Succeeded) return TurnEnd.Gone;
                    unknown = 0;
                    await Task.Delay(TimeSpan.FromSeconds(1), ct);
                    break;
            }
            if (DateTime.UtcNow >= deadline) return TurnEnd.TimedOut;
        }
    }

    public async Task<bool> CloseAsync(string group, string agent, CancellationToken ct)
    {
        if (_workspaces.TakeTab(group, agent) is not { } tab) return true;
        return (await HerdrCli.CloseTabAsync(tab, ct)).Succeeded;
    }

    public async Task CloseGroupAsync(string group, CancellationToken ct)
    {
        foreach (var workspace in _workspaces.All(group)) await HerdrCli.CloseWorkspaceAsync(workspace, ct);
        _workspaces.Forget(group);
    }

    public void Dispose() => _workspaces.Dispose();

    static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLower(CultureInfo.InvariantCulture);

    [GeneratedRegex("^[a-z][a-z0-9_-]{0,31}$")] private static partial Regex ValidName();
}
