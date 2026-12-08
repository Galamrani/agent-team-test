using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Api;

/// <param name="TaskId">A task, or null for the next todo task.</param>
/// <param name="All">--all: every todo task, one after another (independent tasks only).</param>
/// <param name="Approved">--yes: no plan approval stop.</param>
/// <param name="SkipBaseline">--skip-baseline: don't run TEST_CMD on the base branch first.</param>
public sealed record RunRequest(string? TaskId = null, bool All = false, bool Approved = false, bool SkipBaseline = false);

public sealed record TaskOutcome(string TaskId, Outcome Outcome);

/// <summary>One outcome per task that ran.</summary>
public sealed record RunResult(IReadOnlyList<TaskOutcome> Tasks)
{
    public bool AnyBlockedOrFailed => Tasks.Any(t => t.Outcome is BlockedOutcome or FailedOutcome);
}

/// <param name="Job">Who gets the answer: "plan" or a job such as s2 or fix1.</param>
public sealed record AnswerResult(string TaskId, string Job, string Message);

public sealed record CleanResult(IReadOnlyList<string> RemovedWorktrees, IReadOnlyList<string> Messages);

public enum DoctorLevel { Ok, Warn, Fail }

public sealed record DoctorLine(DoctorLevel Level, string Message)
{
    public string Render() => $"  {(Level switch { DoctorLevel.Ok => "ok", DoctorLevel.Warn => "warn", _ => "FAIL" }),-5} {Message}";
}

/// <param name="RunLog">Where the details are (run.log of the doctor's run folder).</param>
/// <param name="Logs">The doctor's logs/ folder.</param>
public sealed record DoctorReport(IReadOnlyList<DoctorLine> Lines, string RunLog, string Logs)
{
    public bool AllGood => Lines.All(l => l.Level != DoctorLevel.Fail);
}
