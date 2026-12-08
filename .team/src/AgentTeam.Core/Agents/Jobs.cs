using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Agents;

// What the workflow hands over: typed. The Agents module turns it into .team/io files and words.

/// <param name="Answer">Your answer to the planner's questions, if you gave one (team answer).</param>
public sealed record PlanJob(IWorktree Worktree, string? Answer);

/// <summary>One unit of developer ⇄ QA work: a subtask (s1), a merge fix (s1m) or a fix (fix0, fix1, ...).</summary>
/// <param name="AgentSuffix">The agents are dev-&lt;slug&gt;-&lt;suffix&gt; and qa-&lt;slug&gt;-&lt;suffix&gt;.</param>
/// <param name="DiffBase">The work is compared against this ref.</param>
/// <param name="MustContain">A ref the branch must contain when done (merge fixes).</param>
/// <param name="Answer">Your answer to this job's last question, if any.</param>
public sealed record DevJob(
    string Name,
    string AgentSuffix,
    IWorktree Worktree,
    Spec Spec,
    string DiffBase,
    string? MustContain = null,
    string? Answer = null);

/// <param name="NoChangeReason">A fix developer answered part of the previous review without changing code.</param>
public sealed record ReviewJob(IWorktree Worktree, string BaseBranch, string PlanJson, string? NoChangeReason);

/// <summary>An agent's report as it wrote it: the file name in .team/io/ and its text.</summary>
public sealed record Report(string File, string Text);

/// <summary>What a developer is asked to do.</summary>
public abstract record Spec;

public sealed record SubtaskSpec(PlannedSubtask Subtask) : Spec;

public sealed record MergeConflictSpec(string SubtaskId, string IntegrationBranch) : Spec;

public sealed record IntegrationTestsFailedSpec(ShellResult Tests) : Spec;

public sealed record ReviewFixSpec(Report Review) : Spec;

/// <summary>Why work came back to the developer.</summary>
public abstract record Feedback;

/// <param name="Round">The round whose test run failed (it names the log file).</param>
public sealed record TestsFailed(ShellResult Tests, int Round) : Feedback;

/// <summary>The tester's FAIL report.</summary>
public sealed record QaReported(Report Report) : Feedback;

// What comes back: typed. The workflow never reads a first line.

public abstract record AgentTurn
{
    /// <summary>After every nudge the agent produced nothing at all (no answer file, no commit, no change).</summary>
    public virtual bool IsSilent => false;
}

public abstract record PlanTurn : AgentTurn;
public sealed record Planned(Plan Plan, string Json) : PlanTurn;
public sealed record PlanFailed(string Why) : PlanTurn;
public sealed record PlanSilent : PlanTurn { public override bool IsSilent => true; }

public abstract record DevTurn : AgentTurn;
public sealed record DevDone : DevTurn;
public sealed record DevNoChange(string Reason) : DevTurn;
public sealed record DevBlocked(string Reason) : DevTurn;
public sealed record DevFailed(string Why) : DevTurn;
public sealed record DevSilent : DevTurn { public override bool IsSilent => true; }

public abstract record QaTurn : AgentTurn;
public sealed record QaPass : QaTurn;
public sealed record QaFail(Report Report) : QaTurn;
public sealed record QaFailed(string Why) : QaTurn;
public sealed record QaSilent : QaTurn { public override bool IsSilent => true; }

public abstract record ReviewTurn : AgentTurn;
public sealed record ReviewApprove(string Title, string Body) : ReviewTurn;
public sealed record ReviewChanges(Report Report) : ReviewTurn;
public sealed record ReviewFailed(string Why) : ReviewTurn;
public sealed record ReviewSilent : ReviewTurn { public override bool IsSilent => true; }
