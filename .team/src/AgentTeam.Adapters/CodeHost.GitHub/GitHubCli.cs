using AgentTeam.Adapters.Shared;
using AgentTeam.Core.Ports;

namespace AgentTeam.Adapters.CodeHost.GitHub;

/// <summary>
/// Pull requests through the GitHub CLI (SPEC.md §12), run in the main checkout. Idempotent: if gh says a PR for
/// the branch already exists, that PR's URL is returned.
/// </summary>
public sealed class GitHubCli(string repositoryRoot) : ICodeHost
{
    public async Task<Health> CheckAsync(bool probe, CancellationToken ct)
    {
        var installed = ProcessRunner.IsInstalled("gh");
        var loggedIn = probe && installed ? (await ProcessRunner.RunAsync("gh", ["auth", "status"], repositoryRoot, ct: ct)).Succeeded : (bool?)null;
        return new Health("gh", installed, loggedIn);
    }

    public async Task<PrResult> EnsurePullRequestAsync(PrDraft pr, CancellationToken ct)
    {
        var bodyFile = Path.Combine(Path.GetTempPath(), $"team-pr-body-{Environment.ProcessId}-{Guid.NewGuid():N}.md");
        await File.WriteAllTextAsync(bodyFile, pr.Body, ct);
        try
        {
            List<string> arguments = ["pr", "create", "--base", pr.BaseBranch, "--head", pr.HeadBranch, "--title", pr.Title, "--body-file", bodyFile];
            if (pr.Draft) arguments.Add("--draft");
            var created = await ProcessRunner.RunAsync("gh", arguments, repositoryRoot, ct: ct);
            if (created.Succeeded && created.OutputLines is [.., var url]) return new PrResult(url, created.Detail);
            if (!created.Error.Contains("already exists", StringComparison.OrdinalIgnoreCase)) return new PrResult(null, created.Detail);

            // gh created it on an earlier try, and the run ended before it saved the URL: reuse the open one.
            var open = await ProcessRunner.RunAsync("gh", ["pr", "view", pr.HeadBranch, "--json", "url", "--jq", ".url"], repositoryRoot, ct: ct);
            return open.Succeeded && open.OutputLines is [.., var existing]
                ? new PrResult(existing, created.Detail)
                : new PrResult(null, created.Detail + "\n" + open.Detail);
        }
        finally
        {
            File.Delete(bodyFile);
        }
    }
}
