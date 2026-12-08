namespace AgentTeam.Core.Ports;

/// <summary>
/// Isolated workspaces, is the base current, commit checks, merge, push. The adapter owns WORKTREE_ROOT,
/// branch creation, git's flags and .git/info/exclude.
/// </summary>
public interface ISourceControl
{
    /// <summary>The main checkout.</summary>
    string RepositoryRoot { get; }

    Task<Health> CheckAsync(CancellationToken ct);

    /// <summary>Can git commit here (user.name/user.email, or the GIT_* variables)?</summary>
    Task<bool> HasIdentityAsync(CancellationToken ct);

    Task<bool> HasRemoteAsync(CancellationToken ct);

    /// <summary>The branch checked out in the main checkout; null on a detached HEAD.</summary>
    Task<string?> CurrentBranchAsync(CancellationToken ct);

    /// <summary>Fetches the base branch and compares it with the remote's. Never pulls.</summary>
    Task<BaseCheck> CheckBaseAsync(string baseBranch, CancellationToken ct);

    Task<BranchPlaces> FindBranchAsync(string branch, CancellationToken ct);

    /// <summary>The worktree of <paramref name="branch"/>, created (with the branch, from <paramref name="startPoint"/>) if needed. Throws <see cref="SourceControlException"/>.</summary>
    Task<IWorktree> EnsureWorktreeAsync(string branch, string startPoint, CancellationToken ct);

    /// <summary>Pushes from the main checkout.</summary>
    Task<PushResult> PushAsync(string branch, CancellationToken ct);

    /// <summary>Removes the task's worktrees and subtask branches, exact names only. Returns the removed worktree paths.</summary>
    Task<IReadOnlyList<string>> RemoveTaskAsync(string slug, bool keepIntegrationBranch, CancellationToken ct);

    /// <summary>Adds repository-relative paths to .git/info/exclude. Returns the ones git tracks anyway.</summary>
    Task<IReadOnlyList<string>> ExcludeFromGitAsync(IEnumerable<string> paths, CancellationToken ct);
}

/// <summary>One git worktree on its own branch.</summary>
public interface IWorktree
{
    string Path { get; }

    /// <summary>The folder name: t1-s2.</summary>
    string Name { get; }

    string Branch { get; }

    /// <summary>True when this call made the worktree.</summary>
    bool Created { get; }

    Task<string> HeadAsync(CancellationToken ct);

    /// <summary>Is HEAD still on <see cref="Branch"/>?</summary>
    Task<bool> IsOnBranchAsync(CancellationToken ct);

    /// <summary>Changed and untracked paths (ignored files, such as .team/io/, don't count).</summary>
    Task<IReadOnlyList<string>> UncommittedAsync(CancellationToken ct);

    Task<int> CommitsSinceAsync(string baseRef, CancellationToken ct);

    /// <summary>Files the commits since the merge base with <paramref name="baseRef"/> touch.</summary>
    Task<IReadOnlyList<string>> ChangedSinceAsync(string baseRef, CancellationToken ct);

    Task<bool> ContainsAsync(string reference, CancellationToken ct);

    /// <summary>Back on its branch, at <paramref name="head"/>, with nothing uncommitted. Says what it undid.</summary>
    Task<Restored> RestoreAsync(string head, CancellationToken ct);

    /// <summary>Merges a branch with a merge commit. A conflict is aborted, so nothing is left half-merged.</summary>
    Task<MergeResult> MergeAsync(string branch, string message, CancellationToken ct);

    Task RemoveAsync(bool deleteBranch, CancellationToken ct);
}

public abstract record BaseCheck;
public sealed record BaseUpToDate : BaseCheck;
public sealed record BaseBehind(int Commits) : BaseCheck;
public sealed record BaseAhead(int Commits) : BaseCheck;
public sealed record BaseDiverged(int Behind, int Ahead) : BaseCheck;
public sealed record BaseNoRemote : BaseCheck;
public sealed record BaseFetchFailed(string Why) : BaseCheck;

public abstract record MergeResult;
public sealed record Merged : MergeResult;
public sealed record MergeConflict(IReadOnlyList<string> Files) : MergeResult;
public sealed record MergeFailed(string Reason) : MergeResult;

[Flags]
public enum BranchPlaces { None = 0, Local = 1, Remote = 2 }

public sealed record Restored(int CommitsUndone, int FilesDiscarded, bool LeftOtherBranch);

/// <param name="Detail">git's own output, for run.log.</param>
public sealed record PushResult(bool Succeeded, string Detail);

/// <summary>A git step failed; <see cref="Detail"/> holds git's own output for run.log.</summary>
public sealed class SourceControlException : Exception
{
    public SourceControlException() { }
    public SourceControlException(string message) : base(message) { }
    public SourceControlException(string message, Exception inner) : base(message, inner) { }
    public SourceControlException(string message, string detail) : base(message) => Detail = detail;

    public string Detail { get; } = "";
}
