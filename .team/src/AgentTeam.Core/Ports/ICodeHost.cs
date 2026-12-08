namespace AgentTeam.Core.Ports;

/// <summary>Where pull requests are opened (GitHub via gh today).</summary>
public interface ICodeHost
{
    /// <summary>Installed? With <paramref name="probe"/>, also: logged in?</summary>
    Task<Health> CheckAsync(bool probe, CancellationToken ct);

    /// <summary>Opens the pull request, or returns the one already open for the branch.</summary>
    Task<PrResult> EnsurePullRequestAsync(PrDraft pr, CancellationToken ct);
}

public sealed record PrDraft(string BaseBranch, string HeadBranch, string Title, string Body, bool Draft);

/// <param name="Detail">The tool's own output, for run.log.</param>
public sealed record PrResult(string? Url, string Detail)
{
    public bool Succeeded => !string.IsNullOrEmpty(Url);
}
