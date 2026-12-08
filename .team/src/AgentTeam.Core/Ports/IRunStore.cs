using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Ports;

/// <summary>The orchestrator's private memory of each run: .team/runs/&lt;slug&gt;/.</summary>
public interface IRunStore
{
    /// <summary>Opens (or creates) a run folder and locks the task until disposed. Throws <see cref="TaskBusyException"/>.</summary>
    Task<IRunFolder> OpenAsync(string slug, CancellationToken ct);

    /// <summary>Deletes the whole run folder. Nothing there is fine.</summary>
    Task DeleteAsync(string slug, CancellationToken ct);
}

/// <summary>One task's run folder, held under the task's lock. Disposing releases the lock.</summary>
public interface IRunFolder : IAsyncDisposable
{
    /// <summary>Where the folder is, for messages: ".team/runs/t1".</summary>
    string Location { get; }

    /// <summary>The state, or null for a new run. A format this build doesn't know throws <see cref="UnknownStateVersionException"/>.</summary>
    Task<RunState?> LoadStateAsync(CancellationToken ct);

    /// <summary>Writes state.json atomically.</summary>
    Task SaveStateAsync(RunState state, CancellationToken ct);

    /// <summary>plan.json as it is now (with your edits), or null.</summary>
    Task<string?> LoadPlanAsync(CancellationToken ct);

    Task SavePlanAsync(string json, CancellationToken ct);

    /// <summary>Moves a plan with questions aside: plan.blocked.json, and no plan.json.</summary>
    Task SetPlanAsideAsync(string json, CancellationToken ct);

    /// <summary>Saves a copy in reports/ (agent notes and reports, pr.md, your answers).</summary>
    Task SaveReportAsync(string name, string content, CancellationToken ct);

    /// <summary>Saves a file in logs/ (setup and baseline output, agent start output).</summary>
    Task SaveLogAsync(string name, string content, CancellationToken ct);

    /// <summary>Copies reports/ and logs/ to attempts/&lt;attempt&gt;/ before a new attempt writes anything.</summary>
    Task KeepAttemptAsync(int attempt, CancellationToken ct);

    /// <summary>Appends text to run.log.</summary>
    void AppendRunLog(string text);
}

/// <summary>Another process runs this task (its lock is taken).</summary>
public sealed class TaskBusyException : Exception
{
    public TaskBusyException() { }
    public TaskBusyException(string message) : base(message) { }
    public TaskBusyException(string message, Exception inner) : base(message, inner) { }
    public TaskBusyException(int? processId) : base("the task is locked by another process") => ProcessId = processId;

    public int? ProcessId { get; }
}

/// <summary>state.json was written by a newer version of the tool.</summary>
public sealed class UnknownStateVersionException : Exception
{
    public UnknownStateVersionException() { }
    public UnknownStateVersionException(string message) : base(message) { }
    public UnknownStateVersionException(string message, Exception inner) : base(message, inner) { }
    public UnknownStateVersionException(int version, string file) : base($"{file} has format {version}") => (Version, File) = (version, file);

    public int Version { get; }
    public string File { get; } = "";
}
