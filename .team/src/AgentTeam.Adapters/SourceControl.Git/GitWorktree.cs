using AgentTeam.Core.Ports;

namespace AgentTeam.Adapters.SourceControl.Git;

/// <summary>One worktree on its own branch.</summary>
internal sealed class GitWorktree(string repository, string path, string branch, bool created) : IWorktree
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Branch { get; } = branch;
    public bool Created { get; } = created;

    public Task<string> HeadAsync(CancellationToken ct) => Git.OutputAsync(Path, ct, "rev-parse", "HEAD");

    public async Task<bool> IsOnBranchAsync(CancellationToken ct) =>
        await Git.OutputAsync(Path, ct, "symbolic-ref", "-q", "--short", "HEAD") == Branch;

    public Task<IReadOnlyList<string>> UncommittedAsync(CancellationToken ct) => Git.UncommittedAsync(Path, ct);

    public Task<int> CommitsSinceAsync(string baseRef, CancellationToken ct) => Git.CountAsync(Path, ct, "rev-list", "--count", $"{baseRef}..HEAD");

    public async Task<IReadOnlyList<string>> ChangedSinceAsync(string baseRef, CancellationToken ct) =>
        (await Git.RunAsync(Path, ct, "diff", "--name-only", $"{baseRef}...HEAD")).OutputLines;

    public Task<bool> ContainsAsync(string reference, CancellationToken ct) => Git.SucceedsAsync(Path, ct, "merge-base", "--is-ancestor", reference, "HEAD");

    public async Task<Restored> RestoreAsync(string head, CancellationToken ct)
    {
        var leftBranch = !await IsOnBranchAsync(ct);
        if (leftBranch) await Git.RunAsync(Path, ct, "checkout", "-q", "-f", Branch);
        var now = await HeadAsync(ct);
        var undone = now == head ? 0 : await Git.CountAsync(Path, ct, "rev-list", "--count", $"{head}..{now}");
        var dirty = (await UncommittedAsync(ct)).Count;
        await Git.RunAsync(Path, ct, "reset", "-q", "--hard", head);
        await Git.RunAsync(Path, ct, "clean", "-fdq");   // ignored files, such as .team/io/, stay
        return new Restored(undone, dirty, leftBranch);
    }

    public async Task<MergeResult> MergeAsync(string branch, string message, CancellationToken ct)
    {
        var merge = await Git.RunAsync(Path, ct, "merge", "--no-ff", "-q", "-m", message, branch);
        if (merge.Succeeded) return new Merged();

        var inProgress = await Git.SucceedsAsync(Path, ct, "rev-parse", "-q", "--verify", "MERGE_HEAD");
        var conflicted = inProgress ? (await Git.RunAsync(Path, ct, "diff", "--name-only", "--diff-filter=U")).OutputLines : [];
        if (inProgress) await Git.RunAsync(Path, ct, "merge", "--abort");
        return conflicted.Count > 0 ? new MergeConflict(conflicted) : new MergeFailed(merge.Detail);
    }

    public async Task RemoveAsync(bool deleteBranch, CancellationToken ct)
    {
        await Git.RunAsync(repository, ct, "worktree", "remove", "--force", Path);
        if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        await Git.RunAsync(repository, ct, "worktree", "prune");
        if (deleteBranch) await Git.RunAsync(repository, ct, "branch", "-q", "-D", Branch);
    }
}
