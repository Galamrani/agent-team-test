using AgentTeam.Adapters.Shared;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Adapters.SourceControl.Git;

/// <summary>
/// git (SPEC.md §11): worktrees under WORKTREE_ROOT, branches, merges, push, .git/info/exclude. Every command runs as
/// `git -C &lt;dir&gt; …` with its arguments as a list.
/// </summary>
public sealed class GitSourceControl : ISourceControl
{
    readonly string _remote;

    GitSourceControl(string repositoryRoot, string teamFolder, string worktreeRoot, string remote)
    {
        RepositoryRoot = repositoryRoot;
        TeamFolder = teamFolder;
        WorktreeRoot = worktreeRoot;
        _remote = remote;
    }

    public string RepositoryRoot { get; }

    /// <summary>The tool's folder relative to the repository root: ".team" ("" when the tool is the repository).</summary>
    public string TeamFolder { get; }

    public string WorktreeRoot { get; }

    /// <param name="teamDirectory">TEAM_DIR: the folder that holds bin/team.</param>
    /// <param name="worktreeRoot">WORKTREE_ROOT; empty = &lt;parent of repo&gt;/&lt;repo folder&gt;-worktrees.</param>
    public static async Task<GitSourceControl> OpenAsync(string teamDirectory, string worktreeRoot, string remote, CancellationToken ct)
    {
        var top = await Git.RunAsync(teamDirectory, ct, "rev-parse", "--show-toplevel");
        if (top.ExitCode == 127) throw new TeamException("git is not installed");
        var root = top.Output.Trim();
        if (!top.Succeeded || root.Length == 0) throw new TeamException($"{teamDirectory} is not inside a git repository");
        var prefix = (await Git.OutputAsync(teamDirectory, ct, "rev-parse", "--show-prefix")).TrimEnd('/');
        var worktrees = worktreeRoot.Length == 0
            ? Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-worktrees")
            : Path.GetFullPath(worktreeRoot, root);
        return new GitSourceControl(root, prefix, worktrees, remote);
    }

    public async Task<Health> CheckAsync(CancellationToken ct) =>
        new("git", ProcessRunner.IsInstalled("git"), await HasIdentityAsync(ct));

    public async Task<bool> HasIdentityAsync(CancellationToken ct) =>
        await Git.SucceedsAsync(RepositoryRoot, ct, "var", "GIT_AUTHOR_IDENT")
        && await Git.SucceedsAsync(RepositoryRoot, ct, "var", "GIT_COMMITTER_IDENT");

    public Task<bool> HasRemoteAsync(CancellationToken ct) => Git.SucceedsAsync(RepositoryRoot, ct, "remote", "get-url", _remote);

    public async Task<string?> CurrentBranchAsync(CancellationToken ct)
    {
        var branch = await Git.OutputAsync(RepositoryRoot, ct, "rev-parse", "--abbrev-ref", "HEAD");
        return branch is "" or "HEAD" ? null : branch;
    }

    public async Task<BaseCheck> CheckBaseAsync(string baseBranch, CancellationToken ct)
    {
        if (!await HasRemoteAsync(ct)) return new BaseNoRemote();
        var fetch = await Git.RunAsync(RepositoryRoot, ct, "fetch", "-q", _remote, baseBranch);
        if (!fetch.Succeeded) return new BaseFetchFailed(fetch.Detail);
        var counts = await Git.RunAsync(RepositoryRoot, ct, "rev-list", "--left-right", "--count", $"{baseBranch}...{_remote}/{baseBranch}");
        var parts = counts.Output.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (!counts.Succeeded || parts.Length != 2 || !int.TryParse(parts[0], out var ahead) || !int.TryParse(parts[1], out var behind))
            return new BaseFetchFailed(counts.Detail);
        return (ahead, behind) switch
        {
            ( > 0, > 0) => new BaseDiverged(behind, ahead),
            (_, > 0) => new BaseBehind(behind),
            ( > 0, _) => new BaseAhead(ahead),
            _ => new BaseUpToDate(),
        };
    }

    public async Task<BranchPlaces> FindBranchAsync(string branch, CancellationToken ct)
    {
        var places = BranchPlaces.None;
        if (await Git.SucceedsAsync(RepositoryRoot, ct, "show-ref", "--verify", "-q", "refs/heads/" + branch)) places |= BranchPlaces.Local;
        if (await HasRemoteAsync(ct))
        {
            var remote = await Git.RunAsync(RepositoryRoot, ct, "ls-remote", "--heads", _remote, "refs/heads/" + branch);
            if (remote.Succeeded && remote.Output.Trim().Length > 0) places |= BranchPlaces.Remote;   // a failure means unknown: don't stop
        }
        return places;
    }

    public async Task<IWorktree> EnsureWorktreeAsync(string branch, string startPoint, CancellationToken ct)
    {
        var path = Path.Combine(WorktreeRoot, Names.WorktreeFolder(branch));
        if (File.Exists(Path.Combine(path, ".git")))
        {
            // A merge left unfinished by a crash or Ctrl+C would make every later merge fail.
            if (await Git.SucceedsAsync(path, ct, "rev-parse", "-q", "--verify", "MERGE_HEAD")) await Git.RunAsync(path, ct, "merge", "--abort");
            return new GitWorktree(RepositoryRoot, path, branch, created: false);
        }

        if (Directory.Exists(path))
        {
            if (Directory.EnumerateFileSystemEntries(path).Any())
                throw new SourceControlException($"{path} exists but is not a git worktree", $"{path} exists but is not a git worktree; move it away");
            Directory.Delete(path);
        }
        Directory.CreateDirectory(WorktreeRoot);
        await Git.RunAsync(RepositoryRoot, ct, "worktree", "prune");
        var exists = await Git.SucceedsAsync(RepositoryRoot, ct, "show-ref", "--verify", "-q", "refs/heads/" + branch);
        var add = exists
            ? await Git.RunAsync(RepositoryRoot, ct, "worktree", "add", "-q", path, branch)
            : await Git.RunAsync(RepositoryRoot, ct, "worktree", "add", "-q", "-b", branch, path, startPoint);
        if (!add.Succeeded) throw new SourceControlException($"git worktree add failed for {branch}", add.Detail);
        return new GitWorktree(RepositoryRoot, path, branch, created: true);
    }

    public async Task<PushResult> PushAsync(string branch, CancellationToken ct)
    {
        var push = await Git.RunAsync(RepositoryRoot, ct, "push", "-q", "-u", _remote, branch);
        return new PushResult(push.Succeeded, push.Detail);
    }

    public async Task<IReadOnlyList<string>> RemoveTaskAsync(string slug, bool keepIntegrationBranch, CancellationToken ct)
    {
        var removed = new List<string>();
        foreach (var path in await TaskWorktreesAsync(slug, ct))
        {
            await Git.RunAsync(RepositoryRoot, ct, "worktree", "remove", "--force", path);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            removed.Add(path);
        }
        await Git.RunAsync(RepositoryRoot, ct, "worktree", "prune");

        var integration = Names.IntegrationBranch(slug);
        var branches = (await Git.RunAsync(RepositoryRoot, ct, "for-each-ref", "--format=%(refname:short)", "refs/heads/team/")).OutputLines;
        foreach (var branch in branches.Where(b => Names.BelongsToTask(slug, b) && !(keepIntegrationBranch && b == integration)))
            await Git.RunAsync(RepositoryRoot, ct, "branch", "-q", "-D", branch);
        return removed;
    }

    /// <summary>The task's worktree folders, exact names only: &lt;slug&gt; and &lt;slug&gt;-s&lt;n&gt; under WORKTREE_ROOT.</summary>
    async Task<IReadOnlyList<string>> TaskWorktreesAsync(string slug, CancellationToken ct)
    {
        var root = Path.TrimEndingDirectorySeparator(WorktreeRoot);
        var names = (await Git.RunAsync(RepositoryRoot, ct, "worktree", "list", "--porcelain")).OutputLines
            .Where(l => l.StartsWith("worktree ", StringComparison.Ordinal))
            .Select(l => l["worktree ".Length..])
            .Where(p => Path.GetDirectoryName(p) == root)
            .Select(Path.GetFileName)
            .ToHashSet();
        if (Directory.Exists(root)) names.UnionWith(Directory.GetDirectories(root).Select(Path.GetFileName));
        return names.OfType<string>().Where(n => Names.BelongsToTask(slug, n)).Order(StringComparer.Ordinal).Select(n => Path.Combine(root, n)).ToList();
    }

    public async Task<IReadOnlyList<string>> ExcludeFromGitAsync(IEnumerable<string> paths, CancellationToken ct)
    {
        var common = await Git.OutputAsync(RepositoryRoot, ct, "rev-parse", "--git-common-dir");
        if (!Path.IsPathRooted(common)) common = Path.Combine(RepositoryRoot, common);
        var exclude = Path.Combine(common, "info", "exclude");
        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        var existing = File.Exists(exclude) ? await File.ReadAllLinesAsync(exclude, ct) : [];
        var tracked = new List<string>();
        foreach (var path in paths)
        {
            if (!existing.Contains(path)) await File.AppendAllTextAsync(exclude, path + "\n", ct);
            if (await Git.SucceedsAsync(RepositoryRoot, ct, "ls-files", "--error-unmatch", path)) tracked.Add(path);
        }
        return tracked;
    }
}
