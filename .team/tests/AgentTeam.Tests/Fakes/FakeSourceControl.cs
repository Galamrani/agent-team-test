using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Tests.Fakes;

/// <summary>
/// git in memory: branches, worktrees with a commit counter, scripted merges. Behaves like <c>GitSourceControl</c>
/// where the workflow relies on it (the source control contract tests prove it).
/// </summary>
public sealed class FakeSourceControl : ISourceControl
{
    readonly object _gate = new();
    int _commits;

    public string RepositoryRoot => "/repo";
    public BaseCheck Base { get; set; } = new BaseUpToDate();
    public bool Identity { get; set; } = true;
    public bool Remote { get; set; } = true;
    public string? Current { get; set; } = "main";
    public HashSet<string> LocalBranches { get; } = ["main"];
    public HashSet<string> RemoteBranches { get; } = ["main"];
    public Dictionary<string, FakeWorktree> Worktrees { get; } = [];
    public HashSet<string> FailingWorktrees { get; } = [];
    public bool FailPush { get; set; }
    public List<string> Pushes { get; } = [];
    public List<string> Excluded { get; } = [];
    public HashSet<string> Tracked { get; } = [];

    /// <summary>What merging a branch gives, in order; when empty, Merged.</summary>
    public Dictionary<string, Queue<MergeResult>> Merges { get; } = [];

    public FakeSourceControl Conflicts(string branch, params MergeResult[] results)
    {
        Merges[branch] = new Queue<MergeResult>(results);
        return this;
    }

    internal string NextCommit()
    {
        lock (_gate) return $"c{++_commits}";
    }

    public Task<Health> CheckAsync(CancellationToken ct) => Task.FromResult(new Health("git", true, Identity));
    public Task<bool> HasIdentityAsync(CancellationToken ct) => Task.FromResult(Identity);
    public Task<bool> HasRemoteAsync(CancellationToken ct) => Task.FromResult(Remote);
    public Task<string?> CurrentBranchAsync(CancellationToken ct) => Task.FromResult(Current);
    public Task<BaseCheck> CheckBaseAsync(string baseBranch, CancellationToken ct) => Task.FromResult(Remote ? Base : new BaseNoRemote());

    public Task<BranchPlaces> FindBranchAsync(string branch, CancellationToken ct)
    {
        lock (_gate)
        {
            var places = BranchPlaces.None;
            if (LocalBranches.Contains(branch)) places |= BranchPlaces.Local;
            if (Remote && RemoteBranches.Contains(branch)) places |= BranchPlaces.Remote;
            return Task.FromResult(places);
        }
    }

    public Task<IWorktree> EnsureWorktreeAsync(string branch, string startPoint, CancellationToken ct)
    {
        lock (_gate)
        {
            if (FailingWorktrees.Contains(branch)) throw new SourceControlException($"git worktree add failed for {branch}", "fatal: nope");
            if (Worktrees.TryGetValue(branch, out var existing) && !existing.Removed)
            {
                existing.Created = false;
                return Task.FromResult<IWorktree>(existing);
            }
            LocalBranches.Add(branch);
            var worktree = new FakeWorktree(this, $"/worktrees/{Names.WorktreeFolder(branch)}", branch, startPoint, NextCommit());
            Worktrees[branch] = worktree;
            return Task.FromResult<IWorktree>(worktree);
        }
    }

    public Task<PushResult> PushAsync(string branch, CancellationToken ct)
    {
        lock (_gate)
        {
            if (FailPush) return Task.FromResult(new PushResult(false, "rejected"));
            Pushes.Add(branch);
            RemoteBranches.Add(branch);
            return Task.FromResult(new PushResult(true, ""));
        }
    }

    public Task<IReadOnlyList<string>> RemoveTaskAsync(string slug, bool keepIntegrationBranch, CancellationToken ct)
    {
        lock (_gate)
        {
            var removed = Worktrees.Values.Where(w => !w.Removed && Names.BelongsToTask(slug, w.Branch)).ToList();
            foreach (var w in removed) w.Removed = true;
            LocalBranches.RemoveWhere(b => Names.BelongsToTask(slug, b) && !(keepIntegrationBranch && b == Names.IntegrationBranch(slug)));
            return Task.FromResult<IReadOnlyList<string>>(removed.Select(w => w.Path).ToList());
        }
    }

    public Task<IReadOnlyList<string>> ExcludeFromGitAsync(IEnumerable<string> paths, CancellationToken ct)
    {
        lock (_gate)
        {
            var list = paths.ToList();
            Excluded.AddRange(list.Where(p => !Excluded.Contains(p)));
            return Task.FromResult<IReadOnlyList<string>>(list.Where(Tracked.Contains).ToList());
        }
    }

    internal MergeResult NextMerge(string branch)
    {
        lock (_gate) return Merges.TryGetValue(branch, out var queue) && queue.Count > 0 ? queue.Dequeue() : new Merged();
    }
}

/// <summary>A worktree in memory: HEAD is a commit name; commits, files and branch switches are what agents "did".</summary>
public sealed class FakeWorktree(FakeSourceControl git, string path, string branch, string startPoint, string head) : IWorktree
{
    public string Path { get; } = path;
    public string Name => Path.Split('/')[^1];
    public string Branch { get; } = branch;
    public bool Created { get; set; } = true;
    public bool Removed { get; set; }
    public string StartPoint { get; } = startPoint;
    public string Head { get; set; } = head;
    public int Commits { get; set; }
    public bool OnBranch { get; set; } = true;
    public List<string> Uncommitted { get; } = [];
    public List<string> Changed { get; } = [];
    public HashSet<string> Contains { get; } = [];
    public List<string> Merged { get; } = [];
    public int Restores { get; private set; }

    /// <summary>An agent commits here.</summary>
    public void Commit(params string[] files)
    {
        Head = git.NextCommit();
        Commits++;
        Changed.AddRange(files);
        Uncommitted.Clear();
    }

    public Task<string> HeadAsync(CancellationToken ct) => Task.FromResult(Head);
    public Task<bool> IsOnBranchAsync(CancellationToken ct) => Task.FromResult(OnBranch);
    public Task<IReadOnlyList<string>> UncommittedAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(Uncommitted.ToList());
    public Task<int> CommitsSinceAsync(string baseRef, CancellationToken ct) => Task.FromResult(Commits);
    public Task<IReadOnlyList<string>> ChangedSinceAsync(string baseRef, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(Changed.ToList());
    public Task<bool> ContainsAsync(string reference, CancellationToken ct) => Task.FromResult(Contains.Contains(reference));

    public Task<Restored> RestoreAsync(string head, CancellationToken ct)
    {
        Restores++;
        var restored = new Restored(Head == head ? 0 : 1, Uncommitted.Count, !OnBranch);
        Head = head;
        OnBranch = true;
        Uncommitted.Clear();
        return Task.FromResult(restored);
    }

    public Task<MergeResult> MergeAsync(string branch, string message, CancellationToken ct)
    {
        var result = git.NextMerge(branch);
        if (result is Merged)
        {
            Merged.Add(message);
            Head = git.NextCommit();
        }
        return Task.FromResult(result);
    }

    public Task RemoveAsync(bool deleteBranch, CancellationToken ct)
    {
        Removed = true;
        if (deleteBranch) git.LocalBranches.Remove(Branch);
        return Task.CompletedTask;
    }
}

public sealed class FakeCodeHost : ICodeHost
{
    public bool Installed { get; set; } = true;
    public bool Fail { get; set; }
    public List<PrDraft> Requests { get; } = [];

    public Task<Health> CheckAsync(bool probe, CancellationToken ct) => Task.FromResult(new Health("gh", Installed, probe ? true : null));

    public Task<PrResult> EnsurePullRequestAsync(PrDraft pr, CancellationToken ct)
    {
        Requests.Add(pr);
        return Task.FromResult(Fail ? new PrResult(null, "gh: not logged in") : new PrResult("https://example.com/pr/1", ""));
    }
}

/// <summary>A runtime that is installed and starts nothing (for the request rules in TeamApi).</summary>
public sealed class IdleRuntime : IAgentRuntime
{
    public bool Installed { get; set; } = true;
    public string? Warning { get; set; }
    public List<string> ClosedGroups { get; } = [];

    public Task<AgentStart> EnsureStartedAsync(AgentSpec agent, IWaitWatcher watcher, CancellationToken ct) => Task.FromResult(new AgentStart(StartResult.Started));
    public Task<TurnEnd> SendAsync(string agent, string message, TimeSpan timeout, IWaitWatcher watcher, CancellationToken ct) => Task.FromResult(TurnEnd.Stopped);
    public Task<bool> CloseAsync(string group, string agent, CancellationToken ct) => Task.FromResult(true);

    public Task CloseGroupAsync(string group, CancellationToken ct)
    {
        ClosedGroups.Add(group);
        return Task.CompletedTask;
    }

    public Task<Health> CheckAsync(bool probe, CancellationToken ct) => Task.FromResult(new Health("herdr", Installed, probe ? true : null, Warning));
}

internal static class TeamTestTexts
{
    public static TeamTexts Roles => new("# Role: Planner\n", "# Role: Developer\n", "# Role: QA\n", "# Role: Reviewer\n", "# Team guidelines\n");

    public static Settings Settings => Core.Settings.Defaults() with { };
}
