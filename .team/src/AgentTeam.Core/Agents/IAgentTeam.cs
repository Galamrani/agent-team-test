using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Agents;

/// <summary>
/// How the workflow talks to agents: one method per kind of turn, each with a typed answer. The workflow never
/// sees a file name, a first line or a nudge; <see cref="FileHandoffAgents"/> owns all of that.
/// </summary>
public interface IAgentTeam
{
    Task<PlanTurn> PlanAsync(PlanJob job, CancellationToken ct);

    Task<DevTurn> DevelopAsync(DevJob job, int round, Feedback? feedback, CancellationToken ct);

    /// <param name="noChangeReason">The developer's NO_CHANGE reason this round, if it gave one.</param>
    Task<QaTurn> TestAsync(DevJob job, int round, string? noChangeReason, CancellationToken ct);

    Task<ReviewTurn> ReviewAsync(ReviewJob job, int round, CancellationToken ct);

    /// <summary>`team doctor`: starts an agent for <paramref name="setup"/> and gives it a one-line file assignment.</summary>
    /// <param name="started">Called once the agent has started, before its turn.</param>
    Task<ProbeResult> ProbeAsync(RoleSetup setup, int number, string directory, Action started, CancellationToken ct);

    /// <summary>Closes agents whose work is done (merged, approved), so they don't hold memory until `team clean`.</summary>
    Task ReleaseAsync(IReadOnlyList<string> agents, CancellationToken ct);

    /// <summary>True when the runtime's status replies could not be read during this run (doctor reports it).</summary>
    bool StatusFieldUnrecognised { get; }
}

/// <summary>
/// The callbacks the Agents module reports through. Implemented by the workflow's run log, so every nudge and
/// every alert reaches run.log.
/// </summary>
public interface IAgentLog
{
    void Info(string? tag, string message);

    /// <summary>A "!! NEEDS YOU" line, the bell and NOTIFY_CMD.</summary>
    Task AlertAsync(string? tag, string message, CancellationToken ct);

    /// <summary>Raw output (git, herdr), to run.log only.</summary>
    void Raw(string text);
}

public enum ProbeResult { DidNotStart, NoAnswer, Answered }
