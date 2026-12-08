namespace AgentTeam.Core.Domain;

/// <summary>Where a run stands. Blocked is a flag on the current stage, not a stage.</summary>
public enum Stage { Planning, AwaitingApproval, Building, Reviewing, Publishing, Done }

/// <summary>
/// The run's memory, saved as runs/&lt;slug&gt;/state.json: the truth the board is a copy of (SPEC.md §6.5).
/// Immutable; the workflow changes it only through <c>Run.UpdateAsync(s =&gt; s with { ... })</c>.
/// </summary>
public sealed record RunState
{
    public const int FormatVersion = 1;

    public int Version { get; init; } = FormatVersion;
    public required string TaskId { get; init; }
    public int Attempt { get; init; } = 1;
    public Stage Stage { get; init; } = Stage.Planning;
    public BlockedFlag? Blocked { get; init; }
    public required string BaseBranch { get; init; }
    public required string IntegrationBranch { get; init; }
    public bool TaskWorktreeSetUp { get; init; }
    public bool PlanApproved { get; init; }
    public IReadOnlyList<SubtaskRun> Subtasks { get; init; } = [];
    public PullRequestText? PullRequest { get; init; }
    public string? PrUrl { get; init; }
    public IReadOnlyList<Answer> Answers { get; init; } = [];

    /// <summary>What the board shows for this state.</summary>
    public TaskState BoardStatus => Blocked is not null ? TaskState.Blocked : Stage switch
    {
        Stage.Planning => TaskState.Planning,
        Stage.AwaitingApproval => TaskState.Planned,
        Stage.Building => TaskState.InProgress,
        Stage.Reviewing => TaskState.Review,
        Stage.Publishing => TaskState.Approved,
        Stage.Done => TaskState.PrOpen,
        _ => throw new InvalidOperationException($"unknown stage {Stage}"),
    };

    /// <summary>The copy of this state the board receives.</summary>
    public TaskProgress ToProgress() => new(
        BoardStatus, IntegrationBranch, PrUrl,
        Subtasks.Select(s => new SubtaskView(s.Id, s.Title, s.DependsOn, s.Status)).ToList());

    public SubtaskRun Subtask(string id) => Subtasks.First(s => s.Id == id);

    public RunState WithSubtask(string id, Func<SubtaskRun, SubtaskRun> change) =>
        this with { Subtasks = Subtasks.Select(s => s.Id == id ? change(s) : s).ToList() };

    /// <summary>True while no subtask has started: then a (new or edited) plan may replace the list.</summary>
    public bool NoSubtaskStarted => Subtasks.All(s => s.Status == SubtaskState.Todo);

    /// <summary>
    /// Takes the plan's subtasks if none has started, then sets every subtask that is not merged back to todo,
    /// so blocked and interrupted subtasks are retried. One that stopped during QA gets its leftovers discarded.
    /// </summary>
    public RunState WithPlan(Plan plan)
    {
        var subtasks = NoSubtaskStarted
            ? plan.Subtasks.Select(p => new SubtaskRun(p.Id, p.Title, p.DependsOn, SubtaskState.Todo)).ToList()
            : Subtasks.ToList();
        return (this with { Subtasks = subtasks }).WithUnmergedReset();
    }

    public RunState WithUnmergedReset() => this with
    {
        Subtasks = Subtasks.Select(s => s.Status == SubtaskState.Merged ? s : s with
        {
            Status = SubtaskState.Todo,
            BlockedReason = null,
            BlockedJob = null,
            DiscardLeftovers = s.DiscardLeftovers || s.Status == SubtaskState.Qa,
        }).ToList(),
    };

    /// <summary>The jobs you can answer (SPEC.md §7.10): the planner's questions, blocked subtasks and fixes.</summary>
    public IReadOnlyList<string> BlockedJobs()
    {
        if (Blocked?.Job == Names.PlanJob) return [Names.PlanJob];
        var jobs = Subtasks.Where(s => s.Status == SubtaskState.Blocked).Select(s => s.BlockedJob ?? s.Id).ToList();
        if (Blocked?.Job is { } job && !jobs.Contains(job)) jobs.Add(job);
        return jobs;
    }

    /// <summary>The answers not yet handed to the agent that does <paramref name="job"/>'s work next.</summary>
    public IReadOnlyList<Answer> AnswersFor(string job) => Answers.Where(a => !a.Delivered && AnswerGoesTo(a.Job, job)).ToList();

    public RunState WithAnswersDelivered(string job) => this with
    {
        Answers = Answers.Select(a => !a.Delivered && AnswerGoesTo(a.Job, job) ? a with { Delivered = true } : a).ToList(),
    };

    // An answer reaches the same agent: s1 and s1m share dev-<t>-s1, every fix job shares dev-<t>-fix.
    static bool AnswerGoesTo(string answeredJob, string job) =>
        answeredJob == job
        || (Names.SubtaskOfJob(answeredJob) is { } subtask && subtask == Names.SubtaskOfJob(job))
        || (Names.IsFixJob(answeredJob) && Names.IsFixJob(job));
}

/// <param name="Job">The job that asked: "plan", a job name such as s2 or fix1, or null for a run-level stop.</param>
public sealed record BlockedFlag(string Reason, string? Job);

public sealed record SubtaskRun(
    string Id,
    string Title,
    IReadOnlyList<string> DependsOn,
    SubtaskState Status,
    bool SetUp = false,
    string? BlockedReason = null,
    string? BlockedJob = null,
    bool DiscardLeftovers = false);

public sealed record PullRequestText(string Title, string Body);

/// <summary>Your answer to a question (team answer), handed to the agent in its next assignment.</summary>
public sealed record Answer(string Job, string Text, DateTime SavedAt, bool Delivered);
