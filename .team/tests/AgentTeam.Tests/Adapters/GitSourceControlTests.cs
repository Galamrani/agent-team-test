using AgentTeam.Adapters.SourceControl.Git;
using AgentTeam.Core.Ports;
using AgentTeam.Tests.Fakes;

namespace AgentTeam.Tests.Adapters;

public sealed class GitSourceControlTests : IDisposable
{
    readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    Task<GitSourceControl> GitAsync(string worktreeRoot = "") => GitSourceControl.OpenAsync(_repo.TeamDirectory, worktreeRoot, "origin", default);

    string Other()
    {
        var other = Path.Combine(_repo.Directory, "other");
        TempRepo.Git(_repo.Directory, "clone", "-q", "-b", "main", _repo.Origin!, other);
        return other;
    }

    [Fact]
    public async Task ItFindsTheRepositoryAndTheToolFolder()
    {
        var git = await GitAsync();
        Assert.Equal(_repo.Root, git.RepositoryRoot);
        Assert.Equal(".team", git.TeamFolder);
        Assert.Equal(_repo.WorktreeRoot, git.WorktreeRoot);
        Assert.Equal("main", await git.CurrentBranchAsync(default));
    }

    [Fact]
    public async Task OutsideARepositoryIsAnError()
    {
        var outside = Path.Combine(_repo.Directory, "outside");
        Directory.CreateDirectory(outside);
        var e = await Assert.ThrowsAsync<Core.TeamException>(() => GitSourceControl.OpenAsync(outside, "", "origin", default));
        Assert.EndsWith("is not inside a git repository", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheBaseCheckSeesBehindAheadDivergedAndNoRemote()
    {
        var git = await GitAsync();
        Assert.IsType<BaseUpToDate>(await git.CheckBaseAsync("main", default));

        var other = Other();
        _repo.Commit(other, "x.txt", "1");
        _repo.Commit(other, "y.txt", "2");
        TempRepo.Git(other, "push", "-q", "origin", "main");
        Assert.Equal(new BaseBehind(2), await git.CheckBaseAsync("main", default));
        Assert.Equal("main", TempRepo.Git(_repo.Root, "rev-parse", "--abbrev-ref", "HEAD"));   // never pulls

        _repo.Commit(_repo.Root, "z.txt", "3");
        Assert.Equal(new BaseDiverged(Behind: 2, Ahead: 1), await git.CheckBaseAsync("main", default));

        TempRepo.Git(_repo.Root, "reset", "-q", "--hard", "origin/main");
        _repo.Commit(_repo.Root, "z.txt", "3");
        Assert.Equal(new BaseAhead(1), await git.CheckBaseAsync("main", default));

        TempRepo.Git(_repo.Root, "remote", "remove", "origin");
        Assert.IsType<BaseNoRemote>(await git.CheckBaseAsync("main", default));
    }

    [Fact]
    public async Task WorktreesAreMadeOnceAndBranchesFound()
    {
        var git = await GitAsync();
        var first = await git.EnsureWorktreeAsync("team/t1", "main", default);
        var again = await git.EnsureWorktreeAsync("team/t1", "main", default);
        Assert.True(first.Created);
        Assert.False(again.Created);
        Assert.Equal(Path.Combine(_repo.WorktreeRoot, "t1"), first.Path);
        Assert.Equal("t1", first.Name);
        Assert.Equal(BranchPlaces.Local, await git.FindBranchAsync("team/t1", default));

        Assert.True((await git.PushAsync("team/t1", default)).Succeeded);
        Assert.Equal(BranchPlaces.Local | BranchPlaces.Remote, await git.FindBranchAsync("team/t1", default));
        await first.RemoveAsync(deleteBranch: true, default);
        Assert.False(Directory.Exists(first.Path));
        Assert.Equal(BranchPlaces.Remote, await git.FindBranchAsync("team/t1", default));
    }

    [Fact]
    public async Task AConflictAnotherMergeFailureAndAnUnfinishedMergeAreToldApart()
    {
        var git = await GitAsync();
        var task = await git.EnsureWorktreeAsync("team/t1", "main", default);
        var s1 = await git.EnsureWorktreeAsync("team/t1-s1", "team/t1", default);
        var s2 = await git.EnsureWorktreeAsync("team/t1-s2", "team/t1", default);
        _repo.Commit(s1.Path, "shared.txt", "from s1\n");
        _repo.Commit(s2.Path, "shared.txt", "from s2\n");

        Assert.IsType<Merged>(await task.MergeAsync("team/t1-s1", "Merge s1: first", default));
        Assert.Equal("Merge s1: first", TempRepo.Git(task.Path, "log", "-1", "--format=%s"));
        var head = await task.HeadAsync(default);
        var conflict = Assert.IsType<MergeConflict>(await task.MergeAsync("team/t1-s2", "Merge s2: second", default));
        Assert.Equal(["shared.txt"], conflict.Files);
        Assert.Equal(head, await task.HeadAsync(default));                                       // aborted: nothing half-merged
        Assert.False(TempRepo.Succeeds(task.Path, "rev-parse", "-q", "--verify", "MERGE_HEAD"));

        File.WriteAllText(Path.Combine(task.Path, "README.md"), "my edit\n");                   // uncommitted, in the way
        _repo.Commit(s2.Path, "README.md", "s2 readme\n");
        var failed = Assert.IsType<MergeFailed>(await task.MergeAsync("team/t1-s2", "Merge s2: second", default));
        Assert.Contains("README.md", failed.Reason);

        File.WriteAllText(Path.Combine(task.Path, "README.md"), "readme\n");
        TempRepo.Succeeds(task.Path, "merge", "team/t1-s2");                                    // a merge left unfinished by Ctrl+C
        Assert.True(TempRepo.Succeeds(task.Path, "rev-parse", "-q", "--verify", "MERGE_HEAD"));
        await git.EnsureWorktreeAsync("team/t1", "main", default);
        Assert.False(TempRepo.Succeeds(task.Path, "rev-parse", "-q", "--verify", "MERGE_HEAD"));
    }

    [Fact]
    public async Task RestoreUndoesACommitAndABranchSwitch()
    {
        var git = await GitAsync();
        var worktree = await git.EnsureWorktreeAsync("team/t1", "main", default);
        var head = await worktree.HeadAsync(default);
        TempRepo.Git(worktree.Path, "switch", "-q", "-c", "elsewhere");
        _repo.Commit(worktree.Path, "a.txt", "a");
        File.WriteAllText(Path.Combine(worktree.Path, "stray.txt"), "x");
        Assert.False(await worktree.IsOnBranchAsync(default));

        var restored = await worktree.RestoreAsync(head, default);
        Assert.True(restored.LeftOtherBranch);
        Assert.Equal(1, restored.FilesDiscarded);
        Assert.True(await worktree.IsOnBranchAsync(default));
        Assert.Equal(head, await worktree.HeadAsync(default));
        Assert.Empty(await worktree.UncommittedAsync(default));

        _repo.Commit(worktree.Path, "b.txt", "b");
        Assert.Equal(1, (await worktree.RestoreAsync(head, default)).CommitsUndone);
        Assert.Equal(head, await worktree.HeadAsync(default));
    }

    [Fact]
    public async Task CommitChecks()
    {
        var git = await GitAsync();
        var worktree = await git.EnsureWorktreeAsync("team/t1-s1", "main", default);
        Assert.Equal(0, await worktree.CommitsSinceAsync("main", default));
        _repo.Commit(worktree.Path, ".team/config.sh", "x");
        _repo.Commit(worktree.Path, "src/a.txt", "a");
        Assert.Equal(2, await worktree.CommitsSinceAsync("main", default));
        Assert.Equal([".team/config.sh", "src/a.txt"], await worktree.ChangedSinceAsync("main", default));
        Assert.True(await worktree.ContainsAsync("main", default));
        Assert.True(await worktree.ContainsAsync("team/t1-s1", default));
    }

    [Fact]
    public async Task TheIdentityCheckFailsWithoutOneAndAcceptsTheGitVariables()
    {
        var git = await GitAsync();
        var config = Path.Combine(_repo.Directory, "strict.gitconfig");
        File.WriteAllText(config, "[user]\n\tuseConfigOnly = true\n");
        string[] keys = ["GIT_AUTHOR_NAME", "GIT_AUTHOR_EMAIL", "GIT_COMMITTER_NAME", "GIT_COMMITTER_EMAIL"];
        var saved = keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
            Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
            Assert.True(await git.HasIdentityAsync(default));             // only the GIT_* variables
            foreach (var key in keys) Environment.SetEnvironmentVariable(key, null);
            Assert.False(await git.HasIdentityAsync(default));
        }
        finally
        {
            foreach (var (key, value) in saved) Environment.SetEnvironmentVariable(key, value);
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", null);
            Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", null);
        }
    }

    [Fact]
    public async Task CleanRemovesExactNamesOnly()
    {
        var git = await GitAsync();
        foreach (var branch in new[] { "team/api", "team/api-s1", "team/api-s2", "team/api-v2", "team/api-v2-s1" })
            await git.EnsureWorktreeAsync(branch, "main", default);

        var removed = await git.RemoveTaskAsync("api", keepIntegrationBranch: true, default);
        Assert.Equal(["api", "api-s1", "api-s2"], removed.Select(Path.GetFileName));
        var branches = TempRepo.Git(_repo.Root, "for-each-ref", "--format=%(refname:short)", "refs/heads/team/").Split('\n');
        Assert.Equal(["team/api", "team/api-v2", "team/api-v2-s1"], branches);
        Assert.True(Directory.Exists(Path.Combine(_repo.WorktreeRoot, "api-v2")));
        Assert.True(Directory.Exists(Path.Combine(_repo.WorktreeRoot, "api-v2-s1")));

        await git.RemoveTaskAsync("api", keepIntegrationBranch: false, default);
        Assert.False(TempRepo.Succeeds(_repo.Root, "rev-parse", "-q", "--verify", "refs/heads/team/api"));
        Assert.True(TempRepo.Succeeds(_repo.Root, "rev-parse", "-q", "--verify", "refs/heads/team/api-v2"));
    }

    [Fact]
    public async Task LocalFilesAreExcludedAndTrackedOnesReported()
    {
        var git = await GitAsync();
        _repo.Write(".team/tasks.json", "{}");
        TempRepo.Git(_repo.Root, "add", ".team/tasks.json");
        TempRepo.Git(_repo.Root, "commit", "-qm", "board");
        var tracked = await git.ExcludeFromGitAsync([".team/io/", ".team/runs/", ".team/tasks.json"], default);
        Assert.Equal([".team/tasks.json"], tracked);
        await git.ExcludeFromGitAsync([".team/io/"], default);
        var exclude = File.ReadAllLines(Path.Combine(_repo.Root, ".git", "info", "exclude"));
        Assert.Equal(1, exclude.Count(l => l == ".team/runs/"));
    }
}
