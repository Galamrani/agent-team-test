namespace AgentTeam.Core.Ports;

/// <summary>
/// Where agents physically run (herdr tabs today). The turn protocol above it is the same for every runtime.
/// Agent names here are the core's short names (dev-t1-s1); a runtime may prefix them internally.
/// </summary>
public interface IAgentRuntime
{
    /// <summary>Starts the agent unless it is already running. Idempotent.</summary>
    Task<AgentStart> EnsureStartedAsync(AgentSpec agent, IWaitWatcher watcher, CancellationToken ct);

    /// <summary>Sends a message (waiting first if the agent is busy) and returns once the agent has stopped.</summary>
    Task<TurnEnd> SendAsync(string agent, string message, TimeSpan timeout, IWaitWatcher watcher, CancellationToken ct);

    /// <summary>Closes one agent whose work is done. Best effort: false when it could not.</summary>
    Task<bool> CloseAsync(string group, string agent, CancellationToken ct);

    /// <summary>Closes everything opened for a group (a task): <c>team clean</c>.</summary>
    Task CloseGroupAsync(string group, CancellationToken ct);

    /// <summary>Installed? With <paramref name="probe"/>, also: answering?</summary>
    Task<Health> CheckAsync(bool probe, CancellationToken ct);
}

/// <param name="Name">The core's short name: dev-t1-s1.</param>
/// <param name="Directory">The agent's working directory (its worktree).</param>
/// <param name="Group">What the agent belongs to: the task's slug (or "doctor").</param>
/// <param name="GroupDirectory">Where the group's window opens (the task worktree).</param>
public sealed record AgentSpec(string Name, string Kind, IReadOnlyList<string> Arguments, string Directory, string Group, string GroupDirectory);

public enum StartResult { Started, NoWindow, Failed }

/// <param name="Output">What the runtime printed while starting the agent (saved to logs/&lt;agent&gt;.start), if it started one.</param>
public sealed record AgentStart(StartResult Result, string? Output = null, string Detail = "");

public enum TurnEnd { Stopped, TimedOut, Gone, StayedBlocked }

/// <summary>
/// Implemented by the core (Agents module) and handed to every runtime call: the runtime decides WHEN you are
/// needed, the core alerts you and writes run.log.
/// </summary>
public interface IWaitWatcher
{
    /// <param name="why">The rest of the sentence after the agent's name, e.g. "is waiting for an answer ...".</param>
    Task NeedsYouAsync(string agent, string why, CancellationToken ct);

    void Answered(string agent, TimeSpan waited);

    /// <summary>The runtime's reply had no status it could read; it treats the agent as idle.</summary>
    void StatusUnreadable(string agent, string reply);
}

/// <summary>Whether an outside tool is there and answers.</summary>
/// <param name="Answering">Null when not checked.</param>
/// <param name="Warning">Something to tell you that doesn't stop anything.</param>
public sealed record Health(string Tool, bool Installed, bool? Answering = null, string? Warning = null);
