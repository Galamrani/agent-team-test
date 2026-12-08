namespace AgentTeam.Adapters.Runtime.Herdr;

/// <summary>
/// One herdr workspace per group (task), one labelled tab per agent. The ids live in the run folder's panes/:
/// task.cur (the current workspace), task.ws (every workspace opened, for `team clean`), &lt;agent&gt;.tab.
/// If you close the workspace by hand, the next tab opens a new one.
/// </summary>
internal sealed class HerdrWorkspaces(string runsRoot) : IDisposable
{
    readonly SemaphoreSlim _create = new(1, 1);   // agents start in parallel; one workspace creation at a time

    public string Panes(string group) => Path.Combine(runsRoot, group, "panes");

    string CurrentFile(string group) => Path.Combine(Panes(group), "task.cur");
    string HistoryFile(string group) => Path.Combine(Panes(group), "task.ws");
    string TabFile(string group, string agent) => Path.Combine(Panes(group), agent + ".tab");

    string? Current(string group) =>
        File.Exists(CurrentFile(group)) && File.ReadAllText(CurrentFile(group)).Trim() is { Length: > 0 } id ? id : null;

    /// <summary>Opens a tab for an agent and returns its pane, or null (with herdr's output).</summary>
    public async Task<(string? Pane, string Detail)> OpenTabAsync(string group, string groupDirectory, string agent, string directory, CancellationToken ct)
    {
        Directory.CreateDirectory(Panes(group));
        var detail = "";
        if (Current(group) is null)
        {
            detail = await EnsureWorkspaceAsync(group, groupDirectory, replacing: null, ct);
            if (Current(group) is null) return (null, detail);
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var workspace = Current(group)!;
            var (pane, tab, tabDetail) = await HerdrCli.CreateTabAsync(workspace, directory, agent, ct);
            detail = tabDetail;
            if (pane is not null)
            {
                if (tab is not null) await File.WriteAllTextAsync(TabFile(group, agent), tab + "\n", ct);
                return (pane, detail);
            }
            // closed by hand: open a new workspace and retry once
            detail = await EnsureWorkspaceAsync(group, groupDirectory, replacing: workspace, ct);
            if (Current(group) is null) break;
        }
        return (null, detail);
    }

    async Task<string> EnsureWorkspaceAsync(string group, string directory, string? replacing, CancellationToken ct)
    {
        await _create.WaitAsync(ct);
        try
        {
            if (Current(group) is not null && Current(group) != replacing) return "";
            var label = $"team {group}";
            var (id, detail) = await HerdrCli.CreateWorkspaceAsync(directory, label, ct);
            if (id is null) return detail;
            await File.WriteAllTextAsync(CurrentFile(group), id + "\n", ct);
            await File.AppendAllTextAsync(HistoryFile(group), id + "\n", ct);
            return detail;
        }
        finally
        {
            _create.Release();
        }
    }

    /// <summary>The tab an agent was opened in, forgotten once read.</summary>
    public string? TakeTab(string group, string agent)
    {
        var file = TabFile(group, agent);
        if (!File.Exists(file)) return null;
        var tab = File.ReadAllText(file).Trim();
        File.Delete(file);
        return tab.Length > 0 ? tab : null;
    }

    /// <summary>Every workspace ever opened for the group.</summary>
    public IReadOnlyList<string> All(string group)
    {
        var panes = Panes(group);
        if (!Directory.Exists(panes)) return [];
        return Directory.GetFiles(panes, "*.ws")
            .SelectMany(File.ReadAllLines)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Distinct()
            .ToList();
    }

    public void Forget(string group)
    {
        if (Directory.Exists(Panes(group))) Directory.Delete(Panes(group), recursive: true);
    }

    public void Dispose() => _create.Dispose();
}
