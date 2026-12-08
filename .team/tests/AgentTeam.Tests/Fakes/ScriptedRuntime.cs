using AgentTeam.Core.Ports;

namespace AgentTeam.Tests.Fakes;

/// <summary>A runtime whose agents act from a script: each prompt runs <see cref="OnSend"/>, which may write files and commit.</summary>
public sealed class ScriptedRuntime : IAgentRuntime
{
    readonly Dictionary<string, int> _sends = [];

    /// <summary>(agent, message, how many messages this agent got so far) → how the turn ended.</summary>
    public Func<string, string, int, TurnEnd> OnSend { get; set; } = (_, _, _) => TurnEnd.Stopped;

    public StartResult Start { get; set; } = StartResult.Started;
    public List<AgentSpec> Started { get; } = [];
    public List<(string Agent, string Message)> Messages { get; } = [];
    public List<string> Closed { get; } = [];

    /// <summary>Calls the watcher during a turn, as herdr does at a permission prompt.</summary>
    public bool BlockOnce { get; set; }

    public Task<AgentStart> EnsureStartedAsync(AgentSpec agent, IWaitWatcher watcher, CancellationToken ct)
    {
        Started.Add(agent);
        return Task.FromResult(new AgentStart(Start, Start == StartResult.Started ? "started\n" : "boom\n", "boom: not logged in"));
    }

    public async Task<TurnEnd> SendAsync(string agent, string message, TimeSpan timeout, IWaitWatcher watcher, CancellationToken ct)
    {
        Messages.Add((agent, message));
        var n = _sends[agent] = _sends.GetValueOrDefault(agent) + 1;
        if (BlockOnce)
        {
            BlockOnce = false;
            await watcher.NeedsYouAsync(agent, "is waiting for an answer (permission or question) — open its tab in herdr", ct);
            watcher.Answered(agent, TimeSpan.FromMinutes(4));
        }
        return OnSend(agent, message, n);
    }

    public Task<bool> CloseAsync(string group, string agent, CancellationToken ct)
    {
        Closed.Add(agent);
        return Task.FromResult(true);
    }

    public Task CloseGroupAsync(string group, CancellationToken ct) => Task.CompletedTask;

    public Task<Health> CheckAsync(bool probe, CancellationToken ct) => Task.FromResult(new Health("herdr", true, true));
}
