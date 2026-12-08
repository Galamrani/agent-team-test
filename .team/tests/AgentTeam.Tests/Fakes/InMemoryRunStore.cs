using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Tests.Fakes;

/// <summary>Run folders in memory, with the same lock rule as <c>FileRunStore</c>: one holder per task.</summary>
public sealed class InMemoryRunStore : IRunStore
{
    readonly Dictionary<string, InMemoryRunFolder> _folders = [];
    readonly object _gate = new();

    public Task<IRunFolder> OpenAsync(string slug, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_folders.TryGetValue(slug, out var folder)) _folders[slug] = folder = new InMemoryRunFolder($".team/runs/{slug}");
            if (folder.Locked) throw new TaskBusyException(4242);
            folder.Locked = true;
            return Task.FromResult<IRunFolder>(folder);
        }
    }

    public Task DeleteAsync(string slug, CancellationToken ct)
    {
        lock (_gate) _folders.Remove(slug);
        return Task.CompletedTask;
    }

    /// <summary>A folder's content, to arrange or check (no lock taken).</summary>
    public InMemoryRunFolder Folder(string slug)
    {
        lock (_gate)
        {
            if (!_folders.TryGetValue(slug, out var folder)) _folders[slug] = folder = new InMemoryRunFolder($".team/runs/{slug}");
            return folder;
        }
    }

    public bool Has(string slug)
    {
        lock (_gate) return _folders.ContainsKey(slug);
    }
}

public sealed class InMemoryRunFolder(string location) : IRunFolder
{
    readonly object _gate = new();
    int _saving;

    public string Location { get; } = location;
    public bool Locked { get; set; }
    public RunState? State { get; set; }
    public string? Plan { get; set; }
    public string? BlockedPlan { get; private set; }
    public Dictionary<string, string> Reports { get; } = [];
    public Dictionary<string, string> Logs { get; } = [];
    public List<int> KeptAttempts { get; } = [];
    public List<RunState> Saves { get; } = [];
    public System.Text.StringBuilder RunLog { get; } = new();

    /// <summary>A newer format than this build knows (LoadStateAsync refuses it).</summary>
    public int? UnknownVersion { get; set; }

    public Task<RunState?> LoadStateAsync(CancellationToken ct)
    {
        if (UnknownVersion is { } v) throw new UnknownStateVersionException(v, $"{Location}/state.json");
        return Task.FromResult(State);
    }

    public async Task SaveStateAsync(RunState state, CancellationToken ct)
    {
        // Two saves at once would corrupt a real state.json: the fake refuses them.
        if (Interlocked.Exchange(ref _saving, 1) == 1) throw new InvalidOperationException("two saves of state.json at once");
        await Task.Yield();
        lock (_gate)
        {
            State = state;
            Saves.Add(state);
        }
        Volatile.Write(ref _saving, 0);
    }

    public Task<string?> LoadPlanAsync(CancellationToken ct) => Task.FromResult(Plan);

    public Task SavePlanAsync(string json, CancellationToken ct)
    {
        Plan = json;
        return Task.CompletedTask;
    }

    public Task SetPlanAsideAsync(string json, CancellationToken ct)
    {
        BlockedPlan = json;
        Plan = null;
        return Task.CompletedTask;
    }

    public Task SaveReportAsync(string name, string content, CancellationToken ct)
    {
        lock (_gate) Reports[name] = content;
        return Task.CompletedTask;
    }

    public Task SaveLogAsync(string name, string content, CancellationToken ct)
    {
        lock (_gate) Logs[name] = content;
        return Task.CompletedTask;
    }

    public Task KeepAttemptAsync(int attempt, CancellationToken ct)
    {
        lock (_gate) KeptAttempts.Add(attempt);
        return Task.CompletedTask;
    }

    public void AppendRunLog(string text)
    {
        lock (_gate) RunLog.Append(text);
    }

    public ValueTask DisposeAsync()
    {
        Locked = false;
        return ValueTask.CompletedTask;
    }
}
