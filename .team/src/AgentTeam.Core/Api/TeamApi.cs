using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;
using AgentTeam.Core.Workflow;

namespace AgentTeam.Core.Api;

/// <summary>
/// Everything the system can do: Board, Add, Run, Answer, Clean, Doctor. The only way into the core; every
/// frontend calls these. Rules about the request (which task, --all, the tool checks) live here.
/// </summary>
public sealed class TeamApi(
    Settings settings, TeamTexts texts, ITaskBoard board, IRunStore runs, IAgentRuntime runtime,
    ISourceControl git, ICodeHost host, IShell shell, IOperator human)
{
    public Task<IReadOnlyList<TaskItem>> BoardAsync(CancellationToken ct) => board.ListAsync(ct);

    public Task<TaskItem> AddAsync(string title, string? description, CancellationToken ct) =>
        board.AddAsync(new NewTask(title, description ?? ""), ct);

    public async Task<RunResult> RunAsync(RunRequest request, CancellationToken ct)
    {
        await CheckToolsAsync(ct);
        await KeepOutOfGitAsync(ct);
        using var runner = new TaskRunner(settings, board, git, host, shell, human, AgentsFactory ?? AgentsFor);
        var options = new RunOptions(request.Approved, request.SkipBaseline);
        var outcomes = new List<TaskOutcome>();

        if (request.TaskId is { } id)
        {
            var task = await board.FindAsync(id, ct) ?? throw new TeamException($"no task {id} on the board");
            var slug = SlugOf(id);
            await using var folder = await OpenAsync(id, slug, ct);
            outcomes.Add(new TaskOutcome(id, await runner.RunAsync(task, slug, folder, options, ct)));
            return new RunResult(outcomes);
        }

        var seen = new HashSet<string>();   // --all never runs (or reports) a task twice, so it can't loop forever
        while (true)
        {
            var next = await NextTaskAsync(seen, ct);
            if (next is null)
            {
                if (outcomes.Count == 0 || request.All) human.Show(LogLine.Of("no todo tasks on the board"));
                break;
            }
            Outcome outcome;
            await using (next.Value.Folder)
                outcome = await runner.RunAsync(next.Value.Task, next.Value.Slug, next.Value.Folder, options, ct);
            outcomes.Add(new TaskOutcome(next.Value.Task.Id, outcome));
            if (!request.All || outcome.StopsAll) break;
        }
        return new RunResult(outcomes);
    }

    /// <summary>The next todo task by priority (null last, then board order), with its run folder locked.</summary>
    async Task<(TaskItem Task, string Slug, IRunFolder Folder)?> NextTaskAsync(HashSet<string> seen, CancellationToken ct)
    {
        var candidates = (await board.ListAsync(ct))
            .Where(t => t.Status == TaskState.Todo)
            .OrderBy(t => t.Priority ?? int.MaxValue);
        foreach (var task in candidates)
        {
            if (!seen.Add(task.Id)) continue;
            var slug = SlugOf(task.Id);
            IRunFolder folder;
            try
            {
                folder = await runs.OpenAsync(slug, ct);
            }
            catch (TaskBusyException e)
            {
                human.Show(LogLine.Of(Busy(task.Id, e)));
                continue;
            }
            var state = await LoadStateAsync(task.Id, folder, ct);
            if (state is null) return (task, slug, folder);
            await folder.DisposeAsync();
            human.Show(LogLine.Of($"{task.Id} shows todo on the board, but its run is at {StageWord(state.Stage)}. To start over: team clean {task.Id} --reset"));
        }
        return null;
    }

    public async Task<AnswerResult> AnswerAsync(string taskId, string? job, string text, CancellationToken ct)
    {
        _ = await board.FindAsync(taskId, ct) ?? throw new TeamException($"no task {taskId} on the board");
        var slug = SlugOf(taskId);
        await using var folder = await OpenAsync(taskId, slug, ct);
        var state = await LoadStateAsync(taskId, folder, ct) ?? throw new TeamException($"no run for {taskId} yet");

        var open = state.BlockedJobs();
        if (open.Count == 0) throw new TeamException($"{taskId} has no open question");
        string target;
        if (job is not null)
            target = open.Contains(job) ? job : throw new TeamException($"{taskId} has no blocked job {job}");
        else if (open.Count == 1)
            target = open[0];
        else
            throw new TeamException($"{taskId} has several blocked jobs ({string.Join(", ", open)}): name one: team answer {taskId} {open[0]} \"…\"");

        var number = state.Answers.Count(a => a.Job == target) + 1;
        await folder.SaveStateAsync(state with { Answers = [.. state.Answers, new Answer(target, text, DateTime.UtcNow, false)] }, ct);
        await folder.SaveReportAsync($"answer-{target}-{number}.md", text.EndsWith('\n') ? text : text + "\n", ct);
        folder.AppendRunLog($"{new LogLine(DateTime.Now, slug, $"answer for {target} saved (reports/answer-{target}-{number}.md)").Render()}\n");
        var who = target == Names.PlanJob ? $"the planner of {taskId}" : $"the developer of {taskId} {target}";
        return new AnswerResult(taskId, target, $"saved: {who} gets your answer on the next run: team run {taskId}");
    }

    public async Task<CleanResult> CleanAsync(string taskId, bool reset, CancellationToken ct)
    {
        var slug = SlugOf(taskId);
        await using var folder = await OpenAsync(taskId, slug, ct);   // refused while the task runs
        return await new Cleaner(settings, runs, runtime, git, board).CleanAsync(taskId, slug, folder, reset, ct);
    }

    public async Task<DoctorReport> DoctorAsync(CancellationToken ct)
    {
        try
        {
            return await new Doctor(settings, texts, runs, runtime, git, host, human).RunAsync(this, ct);
        }
        catch (TaskBusyException e)
        {
            throw new TeamException(Busy("team doctor", e));
        }
    }

    // ---- shared rules --------------------------------------------------------------------------

    /// <summary>The message when git can't commit (team run stops with it, team doctor FAILs with it).</summary>
    public const string NoIdentity = "git has no user.name/user.email: agents and merges can't commit. Set them with: " +
                                     "git config --global user.name \"Your Name\" and git config --global user.email you@example.com";

    async Task CheckToolsAsync(CancellationToken ct)
    {
        var agents = await runtime.CheckAsync(probe: false, ct);
        if (!agents.Installed) throw new TeamException($"{agents.Tool} is not installed");
        var vcs = await git.CheckAsync(ct);
        if (!vcs.Installed) throw new TeamException($"{vcs.Tool} is not installed");
        if (!await git.HasIdentityAsync(ct)) throw new TeamException(NoIdentity);
        if (agents.Warning is { } warning) human.Warn(warning);
    }

    /// <summary>The files that must never be committed (SPEC.md §6.6), in every worktree, without touching .gitignore.</summary>
    internal IReadOnlyList<string> LocalFiles =>
    [
        settings.Project.InTeamFolder("io/"),
        settings.Project.InTeamFolder("runs/"),
        settings.Project.InTeamFolder("tasks.json"),
        settings.Project.InTeamFolder("tasks.json.lock"),
        settings.Project.InTeamFolder("config.local.sh"),
    ];

    /// <summary>Adds the local files to .git/info/exclude and warns about any git tracks anyway.</summary>
    internal async Task<IReadOnlyList<string>> KeepOutOfGitAsync(CancellationToken ct, Action<string>? report = null)
    {
        var tracked = await git.ExcludeFromGitAsync(LocalFiles, ct);
        var warnings = tracked.Select(TrackedWarning).ToList();
        foreach (var warning in warnings) (report ?? human.Warn)(warning);
        return warnings;
    }

    internal string TrackedWarning(string path) => path == settings.Project.InTeamFolder("tasks.json")
        ? $"git tracks {path}; it's a local board. Stop tracking it with: git rm --cached {path}"
        : $"git tracks {path}; it should stay local. Stop tracking it with: git rm -r --cached {path}";

    /// <summary>Makes a run's agent team. Workflow tests put a scripted one here; null means the real protocol.</summary>
    internal Func<Run, IAgentTeam>? AgentsFactory { get; init; }

    internal IAgentTeam AgentsFor(Run run) => new FileHandoffAgents(settings, texts, runtime, run.Folder, run.Log, run.Slug, run.Item,
        () => run.TaskWorktree?.Path ?? git.RepositoryRoot);

    internal static string SlugOf(string taskId)
    {
        var slug = Names.Slug(taskId);
        return slug.Length > 0 ? slug : throw new TeamException($"task id '{taskId}' has no letters or digits");
    }

    async Task<IRunFolder> OpenAsync(string taskId, string slug, CancellationToken ct)
    {
        try
        {
            return await runs.OpenAsync(slug, ct);
        }
        catch (TaskBusyException e)
        {
            throw new TeamException(Busy(taskId, e));
        }
    }

    static async Task<RunState?> LoadStateAsync(string taskId, IRunFolder folder, CancellationToken ct)
    {
        try
        {
            return await folder.LoadStateAsync(ct);
        }
        catch (UnknownStateVersionException e)
        {
            throw new TeamException($"{e.File} was written by a newer team (format {e.Version}): update team, or team clean {taskId} --reset");
        }
    }

    static string Busy(string taskId, TaskBusyException e) =>
        e.ProcessId is { } pid ? $"{taskId} is already running in process {pid}" : $"{taskId} is already running in another process";

    internal static string StageWord(Stage stage) => stage switch
    {
        Stage.Planning => "planning",
        Stage.AwaitingApproval => "awaiting_approval",
        Stage.Building => "building",
        Stage.Reviewing => "reviewing",
        Stage.Publishing => "publishing",
        _ => "done",
    };
}
