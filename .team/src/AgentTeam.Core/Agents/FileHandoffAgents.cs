using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Agents;

/// <summary>
/// The turn protocol (SPEC.md §8): for each turn it writes the assignment file, sends the one-line prompt through
/// the runtime, and when the agent stops, lets files and git decide whether the turn is finished, nudging with the
/// missing sentence up to NUDGES times. Read-only roles (planner, QA, reviewer) leave no trace: their commits and
/// leftovers are undone. The only part of the core that touches files, and only the handoff files under .team/io/.
/// One instance per run (or per doctor check).
/// </summary>
public sealed class FileHandoffAgents : IAgentTeam
{
    readonly Settings _settings;
    readonly TeamTexts _texts;
    readonly IAgentRuntime _runtime;
    readonly IRunFolder _folder;
    readonly IAgentLog _log;
    readonly string _group;
    readonly TaskItem? _task;
    readonly Func<string> _groupDirectory;
    readonly Handoff _io;
    int _statusUnreadable;

    /// <param name="group">The task's slug ("doctor" for team doctor): agent names and the runtime's group.</param>
    /// <param name="task">The task the agents work on (null for team doctor).</param>
    /// <param name="groupDirectory">Where the group's window opens: the task worktree.</param>
    public FileHandoffAgents(Settings settings, TeamTexts texts, IAgentRuntime runtime, IRunFolder folder, IAgentLog log,
                             string group, TaskItem? task, Func<string> groupDirectory)
    {
        _settings = settings;
        _texts = texts;
        _runtime = runtime;
        _folder = folder;
        _log = log;
        _group = group;
        _task = task;
        _groupDirectory = groupDirectory;
        _io = new Handoff(settings.Project.TeamFolder);
    }

    public bool StatusFieldUnrecognised => Volatile.Read(ref _statusUnreadable) == 1;

    TaskItem CurrentTask => _task ?? throw new InvalidOperationException("this agent team has no task");

    // ---- planner -------------------------------------------------------------------------------

    public async Task<PlanTurn> PlanAsync(PlanJob job, CancellationToken ct)
    {
        var worktree = job.Worktree;
        await PrepareAsync(worktree.Path, ct);
        await File.WriteAllTextAsync(_io.In(worktree.Path, Handoff.Task), Handoff.TaskText(CurrentTask), ct);
        var output = _io.In(worktree.Path, Handoff.Plan);
        File.Delete(output);

        var limits = _settings.Limits;
        var lines = new List<string>
        {
            $"The task to plan: {_io.Relative(Handoff.Task)}",
            $"At most {limits.MaxSubtasks} subtasks. Up to {limits.MaxParallel} developers work in parallel.",
        };
        if (job.Answer is { } answer) lines.Add($"Your questions were answered: {answer}");
        lines.Add($"Write the plan to: {_io.Relative(Handoff.Plan)}");

        var turn = new Turn(Names.Planner(_group), _settings.Roles.Planner, _texts.Planner, "planner", worktree.Path, worktree,
            _group, Handoff.PlanAssignment, lines, output, ReadOnly: true,
            Check: _ => Task.FromResult(PlanValidator.Check(TurnChecks.ReadText(output), limits.MaxSubtasks).Problem));
        var result = await RunTurnAsync(turn, ct);
        if (result.Status == TurnStatus.Silent) return new PlanSilent();
        if (result.Status == TurnStatus.Failed) return new PlanFailed(result.Why);

        var json = TurnChecks.ReadText(output);
        return new Planned(PlanValidator.Check(json, limits.MaxSubtasks).Plan!, json);
    }

    // ---- developer -----------------------------------------------------------------------------

    public async Task<DevTurn> DevelopAsync(DevJob job, int round, Feedback? feedback, CancellationToken ct)
    {
        var worktree = job.Worktree;
        await PrepareAsync(worktree.Path, ct);
        var noteFile = Handoff.DevNote(job.Name, round);
        var note = _io.In(worktree.Path, noteFile);
        File.Delete(note);
        var headBefore = await worktree.HeadAsync(ct);

        var lines = new List<string>
        {
            $"Task {CurrentTask.Id}: {CurrentTask.Title}",
            $"Your work item: {await WorkItemAsync(job, write: true, ct)}   (round {round})",
        };
        if (job.Answer is { } answer) lines.Add($"Your question was answered: {answer}");
        lines.Add($"You are in a git worktree on branch {worktree.Branch}. Your work is compared against {job.DiffBase}.");
        if (_settings.Project.TestCommand.Length > 0) lines.Add($"Project test command: {_settings.Project.TestCommand}");
        if (feedback is not null) lines.Add($"This work came back to you. Read {await FeedbackAsync(job, feedback, ct)} and deal with every item in it.");
        lines.Add($"When you are finished, write your handoff note to: {_io.Relative(noteFile)}");

        var check = new DeveloperCheck(worktree, note, _io.Relative(noteFile), round, headBefore, job.DiffBase, job.MustContain,
            _settings.Project.AllowTeamEdits ? null : _settings.Project.TeamFolder);
        var turn = new Turn(Names.Developer(_group, job.AgentSuffix), _settings.Roles.Developer, _texts.Developer, "dev",
            worktree.Path, worktree, Tag(job), Handoff.DevAssignment(job.Name, round), lines, note, ReadOnly: false,
            Check: c => TurnChecks.DeveloperAsync(check, c));
        var result = await RunTurnAsync(turn, ct);
        await KeepReportAsync(note, ct);
        if (result.Status == TurnStatus.Silent) return new DevSilent();
        if (result.Status == TurnStatus.Failed) return new DevFailed(result.Why);

        var text = TurnChecks.ReadText(note);
        return FirstLine.Of(text) switch
        {
            FirstLine.Blocked => new DevBlocked(FirstLine.After(text)),
            FirstLine.NoChange => new DevNoChange(FirstLine.After(text)),
            _ => new DevDone(),
        };
    }

    // ---- tester --------------------------------------------------------------------------------

    public async Task<QaTurn> TestAsync(DevJob job, int round, string? noChangeReason, CancellationToken ct)
    {
        var worktree = job.Worktree;
        await PrepareAsync(worktree.Path, ct);
        var reportFile = Handoff.QaReport(job.Name, round);
        var report = _io.In(worktree.Path, reportFile);
        File.Delete(report);

        var lines = new List<string>
        {
            $"Task {CurrentTask.Id}: {CurrentTask.Title}",
            $"Under test: {await WorkItemAsync(job, write: false, ct)}   (QA round {round})",
            $"The change is: git diff {job.DiffBase}...HEAD",
            $"Developer's handoff note (context only): {_io.Relative(Handoff.DevNote(job.Name, round))}",
        };
        if (noChangeReason is not null) lines.Add($"The developer changed nothing this round and says: {noChangeReason}");
        if (_settings.Project.TestCommand.Length > 0) lines.Add($"Project test command: {_settings.Project.TestCommand}");
        var previous = Handoff.QaReport(job.Name, round - 1);
        if (round > 1 && File.Exists(_io.In(worktree.Path, previous)))
            lines.Add($"Your previous report: {_io.Relative(previous)} — verify each bug is fixed, then look for regressions.");
        lines.Add($"Scratch directory for throwaway files: {_io.Relative(Handoff.Scratch)}/");
        lines.Add($"Write your report to: {_io.Relative(reportFile)}");

        var turn = new Turn(Names.Tester(_group, job.AgentSuffix), _settings.Roles.Tester, _texts.Tester, "qa",
            worktree.Path, worktree, Tag(job), Handoff.QaAssignment(job.Name, round), lines, report, ReadOnly: true,
            Check: _ => Task.FromResult(TurnChecks.Verdict(report, FirstLine.Pass, FirstLine.Fail)));
        var result = await RunTurnAsync(turn, ct);
        await KeepReportAsync(report, ct);
        if (result.Status == TurnStatus.Silent) return new QaSilent();
        if (result.Status == TurnStatus.Failed) return new QaFailed(result.Why);

        var text = TurnChecks.ReadText(report);
        return FirstLine.Of(text) == FirstLine.Pass ? new QaPass() : new QaFail(new Report(reportFile, text));
    }

    // ---- reviewer ------------------------------------------------------------------------------

    public async Task<ReviewTurn> ReviewAsync(ReviewJob job, int round, CancellationToken ct)
    {
        var worktree = job.Worktree;
        await PrepareAsync(worktree.Path, ct);
        await File.WriteAllTextAsync(_io.In(worktree.Path, Handoff.Task), Handoff.TaskText(CurrentTask), ct);
        await File.WriteAllTextAsync(_io.In(worktree.Path, Handoff.Plan), job.PlanJson, ct);   // the approved plan
        var reportFile = Handoff.ReviewReport(round);
        var report = _io.In(worktree.Path, reportFile);
        var prText = _io.In(worktree.Path, Handoff.PullRequestText);
        File.Delete(report);
        File.Delete(prText);

        var lines = new List<string>
        {
            $"The task: {_io.Relative(Handoff.Task)}      The plan: {_io.Relative(Handoff.Plan)}",
            $"Review round {round}. The change to review: git diff {job.BaseBranch}...HEAD   (you are on branch {worktree.Branch})",
        };
        if (round > 1)
            lines.Add($"Your previous review: {_io.Relative(Handoff.ReviewReport(round - 1))} — check each blocking item was resolved, then re-review what changed.");
        if (job.NoChangeReason is not null)
            lines.Add($"The developer answered part of your previous review without changing code: {job.NoChangeReason}");
        lines.Add($"Write your review to: {_io.Relative(reportFile)}");
        lines.Add($"If you approve, write the pull request text to: {_io.Relative(Handoff.PullRequestText)}");

        var turn = new Turn(Names.Reviewer(_group), _settings.Roles.Reviewer, _texts.Reviewer, "reviewer",
            worktree.Path, worktree, _group, Handoff.ReviewAssignment(round), lines, report, ReadOnly: true,
            Check: _ => Task.FromResult(TurnChecks.Verdict(report, FirstLine.Approve, FirstLine.Changes, prText)));
        var result = await RunTurnAsync(turn, ct);
        await KeepReportAsync(report, ct);
        if (result.Status == TurnStatus.Silent) return new ReviewSilent();
        if (result.Status == TurnStatus.Failed) return new ReviewFailed(result.Why);

        var text = TurnChecks.ReadText(report);
        if (FirstLine.Of(text) != FirstLine.Approve) return new ReviewChanges(new Report(reportFile, text));
        var pr = TurnChecks.ReadText(prText);
        await _folder.SaveReportAsync(Handoff.PullRequestText, pr, ct);
        return new ReviewApprove(FirstLine.Of(pr).TrimStart('#', ' '), FirstLine.Rest(pr));
    }

    // ---- doctor and closing --------------------------------------------------------------------

    public async Task<ProbeResult> ProbeAsync(RoleSetup setup, int number, string directory, Action started, CancellationToken ct)
    {
        System.IO.Directory.CreateDirectory(_io.Directory(directory));
        var answerFile = $"doctor-{number}.txt";
        var answer = _io.In(directory, answerFile);
        var assignment = $"doctor-{number}-task.md";
        File.Delete(answer);
        var wasStarted = false;
        var turn = new Turn($"doctor-{number}-{Environment.ProcessId}", setup, "", "", directory, null, _group, assignment, [],
            answer, ReadOnly: false,
            Check: _ => Task.FromResult(TurnChecks.IsWritten(answer) ? null : $"The file {answerFile} does not exist."))
        {
            ExactText = $"Create the file {_io.Relative(answerFile)} containing the single word OK. Change nothing else, then stop.\n",
            Nudges = 1,
            Timeout = TimeSpan.FromMinutes(3),
            Started = () => { wasStarted = true; started(); },
        };
        try
        {
            var result = await RunTurnAsync(turn, ct);
            return result.Status == TurnStatus.Finished ? ProbeResult.Answered
                : wasStarted ? ProbeResult.NoAnswer
                : ProbeResult.DidNotStart;
        }
        finally
        {
            File.Delete(answer);
            File.Delete(_io.In(directory, assignment));
        }
    }

    public async Task ReleaseAsync(IReadOnlyList<string> agents, CancellationToken ct)
    {
        foreach (var agent in agents)
            if (!await _runtime.CloseAsync(_group, agent, ct)) _log.Raw($"could not close {agent} (best effort)\n");
    }

    // ---- one turn ------------------------------------------------------------------------------

    enum TurnStatus { Finished, Failed, Silent }

    sealed record TurnResult(TurnStatus Status, string Why);

    /// <param name="RoleFile">The role file's name, for the message when it is missing.</param>
    /// <param name="Answer">The file the agent must write: a note, a report, plan.json.</param>
    sealed record Turn(
        string Agent, RoleSetup Role, string RoleText, string RoleFile, string Directory, IWorktree? Worktree, string Tag,
        string Assignment, IReadOnlyList<string> Lines, string Answer, bool ReadOnly, Func<CancellationToken, Task<string?>> Check)
    {
        public string? ExactText { get; init; }
        public int? Nudges { get; init; }
        public TimeSpan? Timeout { get; init; }
        public Action? Started { get; init; }
    }

    async Task<TurnResult> RunTurnAsync(Turn turn, CancellationToken ct)
    {
        await File.WriteAllTextAsync(_io.In(turn.Directory, turn.Assignment), turn.ExactText ?? AssignmentText(turn), ct);
        var worktree = turn.Worktree;
        var head = worktree is null ? null : await worktree.HeadAsync(ct);
        var dirtyBefore = worktree is null ? "" : string.Join("\n", await worktree.UncommittedAsync(ct));
        var watcher = new Watcher(this, turn.Tag);

        if (!await StartAsync(turn, watcher, ct)) return new TurnResult(TurnStatus.Failed, $"{turn.Agent} did not start");
        turn.Started?.Invoke();

        var nudges = turn.Nudges ?? _settings.Limits.Nudges;
        var timeout = turn.Timeout ?? _settings.Limits.TurnTimeout;
        var message = $"Read the file {_io.Relative(turn.Assignment)} and follow it exactly. It contains your role and your assignment.";
        var produced = false;
        var nudged = 0;
        try
        {
            while (true)
            {
                var end = await _runtime.SendAsync(turn.Agent, message, timeout, watcher, ct);
                if (end == TurnEnd.Gone) return Fail(turn, $"{turn.Agent} is no longer running");
                if (end == TurnEnd.StayedBlocked) return Fail(turn, $"{turn.Agent} stayed blocked");

                produced = produced || await ProducedAsync(turn, head, dirtyBefore, ct);
                var missing = turn.ReadOnly && worktree is not null ? await TurnChecks.ReadOnlyAsync(worktree, head!, ct) : null;
                missing ??= await turn.Check(ct);
                if (missing is null) return new TurnResult(TurnStatus.Finished, "");
                if (end == TurnEnd.TimedOut) return Fail(turn, $"{turn.Agent} ran out of time ({(int)timeout.TotalMinutes}m)");
                if (++nudged > nudges)
                {
                    _log.Info(turn.Tag, $"!! {turn.Agent} stopped without finishing: {missing}");
                    return new TurnResult(produced ? TurnStatus.Failed : TurnStatus.Silent, $"{turn.Agent} stopped without finishing: {missing}");
                }
                _log.Info(turn.Tag, $"{turn.Agent} stopped early ({missing}) — nudging ({nudged}/{nudges})");
                message = $"You stopped before the assignment in {_io.Relative(turn.Assignment)} was complete: {missing} Finish it now.";
            }
        }
        finally
        {
            // A read-only role leaves nothing behind: what it changed or committed is undone.
            if (turn.ReadOnly && worktree is not null && head is not null && !ct.IsCancellationRequested)
            {
                var restored = await worktree.RestoreAsync(head, CancellationToken.None);
                if (restored.FilesDiscarded > 0) _log.Info(turn.Tag, $"{turn.Agent} left changes in the worktree — discarded");
            }
        }
    }

    TurnResult Fail(Turn turn, string why)
    {
        _log.Info(turn.Tag, "!! " + why);
        return new TurnResult(TurnStatus.Failed, why);
    }

    /// <summary>Did the agent do anything at all: write its answer, commit, switch branches or change a file?</summary>
    static async Task<bool> ProducedAsync(Turn turn, string? head, string dirtyBefore, CancellationToken ct)
    {
        if (TurnChecks.IsWritten(turn.Answer)) return true;
        if (turn.Worktree is not { } worktree) return false;
        return await worktree.HeadAsync(ct) != head
               || !await worktree.IsOnBranchAsync(ct)
               || string.Join("\n", await worktree.UncommittedAsync(ct)) != dirtyBefore;
    }

    async Task<bool> StartAsync(Turn turn, Watcher watcher, CancellationToken ct)
    {
        var spec = new AgentSpec(turn.Agent, turn.Role.Kind, turn.Role.ArgumentList, turn.Directory, _group, _groupDirectory());
        var start = await _runtime.EnsureStartedAsync(spec, watcher, ct);
        if (start.Output is { } output) await _folder.SaveLogAsync($"{turn.Agent}.start", output, ct);
        switch (start.Result)
        {
            case StartResult.Started:
                return true;
            case StartResult.NoWindow:
                _log.Info(turn.Tag, $"!! could not open a herdr tab for {turn.Agent}");
                _log.Raw(start.Detail);
                return false;
            default:
                _log.Info(turn.Tag, $"!! {turn.Agent} ({turn.Role.Kind}) did not start: {OneLine(start.Detail)}");
                return false;
        }
    }

    string AssignmentText(Turn turn)
    {
        if (turn.RoleText.Length == 0)
            throw new TeamException($"the role file {_settings.Project.InTeamFolder($"roles/{turn.RoleFile}.md")} is missing or empty");
        return turn.RoleText
               + "\n\n---\n\n# Your assignment\n\n"
               + string.Join("\n", turn.Lines)
               + "\n" + $"Project guidelines (read them first): {_io.Relative(Handoff.Guidelines)}" + "\n";
    }

    /// <summary>Before every turn: io/ and io/scratch/ exist, and io/GUIDELINES.md is fresh.</summary>
    async Task PrepareAsync(string worktree, CancellationToken ct)
    {
        System.IO.Directory.CreateDirectory(_io.In(worktree, Handoff.Scratch));
        var text = _texts.Guidelines;
        foreach (var file in _settings.Project.Guidelines.Where(f => File.Exists(Path.Combine(worktree, f))))
            text += $"\nAlso read and follow: {file} (in this repository)\n";
        await File.WriteAllTextAsync(_io.In(worktree, Handoff.Guidelines), text, ct);
    }

    /// <summary>What the developer and the tester are pointed at; for a developer turn, the spec file is written.</summary>
    async Task<string> WorkItemAsync(DevJob job, bool write, CancellationToken ct)
    {
        var path = job.Worktree.Path;
        var spec = Handoff.Spec(job.Name);
        switch (job.Spec)
        {
            case SubtaskSpec s:
                if (write) await File.WriteAllTextAsync(_io.In(path, spec), Handoff.SubtaskText(s.Subtask), ct);
                return _io.Relative(spec);
            case MergeConflictSpec m:
                if (write) await File.WriteAllTextAsync(_io.In(path, spec), _io.MergeConflictText(m.SubtaskId, m.IntegrationBranch), ct);
                return _io.Relative(spec);
            case IntegrationTestsFailedSpec f:
                if (write)
                {
                    await File.WriteAllTextAsync(_io.In(path, Handoff.IntegrationGateLog), f.Tests.Output, ct);
                    await File.WriteAllTextAsync(_io.In(path, spec), _io.IntegrationFailureText(_settings.Project.TestCommand, job.Worktree.Branch), ct);
                }
                return _io.Relative(spec);
            case ReviewFixSpec r:
                return $"{_io.Relative(r.Review.File)} (fix every item under Blocking)";
            default:
                throw new InvalidOperationException($"unknown spec {job.Spec}");
        }
    }

    /// <summary>Hands the feedback over: a failed test run's output is written to its log file here.</summary>
    async Task<string> FeedbackAsync(DevJob job, Feedback feedback, CancellationToken ct)
    {
        var command = _settings.Project.TestCommand;
        switch (feedback)
        {
            case TestsFailed t:
                var log = Handoff.GateLog(job.Name, t.Round);
                await File.WriteAllTextAsync(_io.In(job.Worktree.Path, log), t.Tests.Output, ct);
                return t.Tests.End == ShellEnd.TimedOut
                    ? $"{_io.Relative(log)} (the output of '{command}', which was stopped after {_settings.Project.TestTimeoutMinutes} minutes: look for a hang or an endless loop)"
                    : $"{_io.Relative(log)} (the output of '{command}', which failed)";
            case QaReported q:
                return $"{_io.Relative(q.Report.File)} (the tester's bug report)";
            default:
                throw new InvalidOperationException($"unknown feedback {feedback}");
        }
    }

    async Task KeepReportAsync(string file, CancellationToken ct)
    {
        if (File.Exists(file)) await _folder.SaveReportAsync(Path.GetFileName(file), await File.ReadAllTextAsync(file, ct), ct);
    }

    string Tag(DevJob job) => $"{_group}/{job.Name}";

    static string OneLine(string text) => string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));

    void OnStatusUnreadable(string tag, string reply)
    {
        if (Interlocked.Exchange(ref _statusUnreadable, 1) == 0)
            _log.Info(tag, $"!! could not read the agent status in herdr's reply (treating it as idle): {OneLine(reply)}");
    }

    /// <summary>The core's side of the runtime's waiting: it alerts you, and every alert reaches run.log.</summary>
    sealed class Watcher(FileHandoffAgents owner, string tag) : IWaitWatcher
    {
        public Task NeedsYouAsync(string agent, string why, CancellationToken ct) => owner._log.AlertAsync(tag, $"{agent} {why}", ct);

        public void Answered(string agent, TimeSpan waited) =>
            owner._log.Info(tag, $"{agent} answered after {(waited.TotalMinutes >= 1 ? $"{(int)waited.TotalMinutes} min" : $"{(int)waited.TotalSeconds} s")}");

        public void StatusUnreadable(string agent, string reply) => owner.OnStatusUnreadable(tag, reply);
    }
}
