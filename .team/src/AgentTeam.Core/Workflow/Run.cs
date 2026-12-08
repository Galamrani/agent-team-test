using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// The context of one run: the task, its <see cref="RunState"/>, its folder and its log. The only way to change
/// the state is <see cref="UpdateAsync"/>: one change at a time, saved to state.json and copied to the board.
/// It also counts silent turns across all agents (SPEC.md §7.6.4).
/// </summary>
public sealed class Run : IDisposable
{
    readonly ITaskBoard _board;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly CancellationTokenSource _agentsDown = new();
    readonly object _silentGate = new();
    string? _lastSilentAgent;
    readonly HashSet<string> _silentJobs = [];

    Run(TaskItem item, string slug, IRunFolder folder, RunLog log, RunState state, bool isNew, ITaskBoard board)
    {
        Item = item;
        Slug = slug;
        Folder = folder;
        Log = log;
        State = state;
        IsNew = isNew;
        Saved = !isNew;
        _board = board;
    }

    public TaskItem Item { get; }
    public string Slug { get; }
    public string Id => Item.Id;
    public IRunFolder Folder { get; }
    public RunLog Log { get; }
    public RunState State { get; private set; }

    /// <summary>No state.json yet: the start checks run. A resumed run keeps the base it started from.</summary>
    public bool IsNew { get; }

    /// <summary>True once state.json exists (a stopped start check saves nothing).</summary>
    public bool Saved { get; private set; }

    /// <summary>The worktree of the integration branch, once it is there.</summary>
    public IWorktree? TaskWorktree { get; set; }

    /// <summary>The plan was printed in this attempt.</summary>
    public bool PlanShown { get; set; }

    public string Tag => Slug;
    public string TagOf(string job) => $"{Slug}/{job}";
    public string ReportsLocation => $"{Folder.Location}/reports/";
    public string RunLogLocation => $"{Folder.Location}/run.log";

    /// <summary>Cancelled when agents can't work: the rest of the wave stops.</summary>
    public CancellationToken AgentsDownToken => _agentsDown.Token;
    public bool AgentsDown => _agentsDown.IsCancellationRequested;

    public Outcome AgentsDownOutcome => Outcome.Failed(
        $"agents aren't producing anything: usage limit or login? Check an agent's tab, then run team run {Id} again", stopsAll: true);

    /// <summary>The end of every message that asks you something.</summary>
    public string AnswerHint(string? job) => job is null
        ? $"Answer with: team answer {Id} \"…\", then team run {Id}"
        : $"Answer with: team answer {Id} {job} \"…\", then team run {Id}";

    /// <summary>Opens the run: its state, or a new one. A resumed run is a new attempt; the earlier one's files are kept.</summary>
    public static async Task<Run> OpenAsync(TaskItem item, string slug, IRunFolder folder, ITaskBoard board, IOperator human, CancellationToken ct)
    {
        var log = new RunLog(human, folder);
        RunState? state;
        try
        {
            state = await folder.LoadStateAsync(ct);
        }
        catch (UnknownStateVersionException e)
        {
            throw new TeamException($"{e.File} was written by a newer team (format {e.Version}): update team, or team clean {item.Id} --reset");
        }

        if (state is null)
        {
            var fresh = new RunState { TaskId = item.Id, BaseBranch = "", IntegrationBranch = Names.IntegrationBranch(slug) };
            return new Run(item, slug, folder, log, fresh, isNew: true, board);
        }

        var run = new Run(item, slug, folder, log, state, isNew: false, board);
        var shown = item.Status;
        var expected = state.BoardStatus;
        if (state.Stage == Stage.Done)
        {
            if (shown != expected) await run.UpdateAsync(s => s, ct);
        }
        else
        {
            await folder.KeepAttemptAsync(state.Attempt, ct);
            await run.UpdateAsync(s => s with { Attempt = s.Attempt + 1, Blocked = null }, ct);
        }
        if (shown != expected)
            log.Info(slug, $"{item.Id} showed {StateWords.Of(shown)} on the board; set back to {StateWords.Of(run.State.BoardStatus)}. " +
                           $"To start over: team clean {item.Id} --reset");
        return run;
    }

    /// <summary>Changes the state, saves state.json and copies the progress to the board, one change at a time.</summary>
    public async Task UpdateAsync(Func<RunState, RunState> change, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var next = change(State);
            await Folder.SaveStateAsync(next, CancellationToken.None);   // the truth: a failure stops the run
            State = next;
            Saved = true;
            await CopyToBoardAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The board is a copy: a failed write is retried, then becomes a warning; the next save repairs it.</summary>
    async Task CopyToBoardAsync()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _board.SaveProgressAsync(Id, State.ToProgress(), CancellationToken.None);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                if (attempt == 3)
                {
                    Log.Info(Tag, $"!! could not update the board ({e.Message}); the next save tries again");
                    return;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// Counts a finished turn. Two silent turns in a row from two different agents mean agents can't work:
    /// returns true, and <see cref="AgentsDownToken"/> is cancelled.
    /// </summary>
    /// <param name="job">The job the turn was for, remembered while the silent streak lasts.</param>
    public bool NoteTurn(string agent, AgentTurn turn, string? job = null)
    {
        lock (_silentGate)
        {
            if (!turn.IsSilent)
            {
                _lastSilentAgent = null;
                _silentJobs.Clear();
                return AgentsDown;
            }
            if (job is not null) _silentJobs.Add(job);
            if (_lastSilentAgent is not null && _lastSilentAgent != agent)
            {
                _agentsDown.Cancel();
                return true;
            }
            _lastSilentAgent = agent;
            return AgentsDown;
        }
    }

    /// <summary>
    /// The jobs whose agents were silent in the streak that ended the run. They were blocked before anyone knew
    /// that agents can't work: they keep their state instead (SPEC.md §7.6.4).
    /// </summary>
    public IReadOnlyCollection<string> SilentJobs
    {
        get
        {
            lock (_silentGate) return _silentJobs.ToList();
        }
    }

    public void Dispose()
    {
        _gate.Dispose();
        _agentsDown.Dispose();
    }
}

/// <param name="Approved">--yes: no plan approval stop.</param>
/// <param name="SkipBaseline">--skip-baseline: don't run TEST_CMD on the base branch first.</param>
public sealed record RunOptions(bool Approved = false, bool SkipBaseline = false);

/// <summary>How one developer ⇄ QA job ended.</summary>
public abstract record JobResult;

/// <param name="NoChangeReason">The developer's NO_CHANGE reason in the last round, if any (the next review reads it).</param>
public sealed record JobPassed(string? NoChangeReason) : JobResult;

public sealed record JobBlocked(string Reason, string Job) : JobResult;

/// <summary>Agents can't work: the job keeps its state, and running again continues.</summary>
public sealed record JobStopped : JobResult;
