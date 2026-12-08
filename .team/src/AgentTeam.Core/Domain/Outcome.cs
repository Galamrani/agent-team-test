namespace AgentTeam.Core.Domain;

/// <summary>
/// How a stage, or a whole run, ended (SPEC.md §7.9). Each carries its reason, so the last line can say why.
/// </summary>
public abstract record Outcome(string Message)
{
    public bool IsDone => this is DoneOutcome;

    /// <summary>True when the reason is the repository's, not the task's: <c>team run --all</c> stops.</summary>
    public virtual bool StopsAll => false;

    public static Outcome Done(string message = "") => new DoneOutcome(message);
    public static Outcome Paused(string message) => new PausedOutcome(message);
    public static Outcome Blocked(string message, string? job = null) => new BlockedOutcome(message, job, false);
    public static Outcome RepositoryBlocked(string message) => new BlockedOutcome(message, null, true);
    public static Outcome Failed(string message, bool stopsAll = false) => new FailedOutcome(message, stopsAll);
}

/// <summary>Finished, or publishing skipped on purpose.</summary>
public sealed record DoneOutcome(string Message) : Outcome(Message);

/// <summary>Stopped on purpose to wait for you (plan review).</summary>
public sealed record PausedOutcome(string Message) : Outcome(Message);

/// <summary>Can't go on until you fix or answer something. <paramref name="Job"/> is the job that asked, if any.</summary>
public sealed record BlockedOutcome(string Message, string? Job, bool RepositoryProblem) : Outcome(Message)
{
    public override bool StopsAll => RepositoryProblem;
}

/// <summary>An outside step failed (push, PR, agents that can't work); running again retries it.</summary>
public sealed record FailedOutcome(string Message, bool RepositoryProblem) : Outcome(Message)
{
    public override bool StopsAll => RepositoryProblem;
}
