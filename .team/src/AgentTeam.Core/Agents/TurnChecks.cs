using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Agents;

/// <summary>
/// Decides from files and git whether a turn is finished (SPEC.md §8.4). Each check returns null when it is,
/// otherwise the one sentence that is sent to the agent as a nudge.
/// </summary>
internal static class TurnChecks
{
    public const string ReadOnlyNudge = "You are read-only: your commit was undone. Write what should change in your report instead.";

    public static string ReadText(string path) => File.Exists(path) ? File.ReadAllText(path) : "";

    public static bool IsWritten(string path) => File.Exists(path) && new FileInfo(path).Length > 0;

    /// <summary>The developer's turn: a status line, everything committed on its branch, new commits, nothing under .team/.</summary>
    public static async Task<string?> DeveloperAsync(DeveloperCheck c, CancellationToken ct)
    {
        if (!IsWritten(c.Note)) return $"The handoff note {c.NoteRelative} does not exist.";
        var status = FirstLine.Of(ReadText(c.Note));
        if (status is not (FirstLine.Done or FirstLine.NoChange or FirstLine.Blocked))
            return $"The first line of {c.NoteRelative} must be exactly '{FirstLine.Done}', '{FirstLine.NoChange}' or '{FirstLine.Blocked}'.";
        if (status == FirstLine.Blocked) return null;   // a valid answer: the workflow calls you
        if (status == FirstLine.NoChange && c.MustContain is not null)
            return $"A merge fix must merge {c.MustContain}: NO_CHANGE is not an answer here.";

        var worktree = c.Worktree;
        var changed = await worktree.UncommittedAsync(ct);
        if (changed.Count > 0)
            return $"The working tree has uncommitted changes ({string.Join(" ", changed.Take(5))} ). " +
                   "Commit what belongs to the work; delete or gitignore the rest.";
        if (!await worktree.IsOnBranchAsync(ct))
            return $"You are no longer on branch {worktree.Branch}. Switch back to it (git switch {worktree.Branch}) and commit your work there.";

        if (status == FirstLine.Done)
        {
            if (c.Round > 1)
            {
                if (await worktree.HeadAsync(ct) == c.HeadBefore) return "There is no new commit since the last round.";
            }
            else if (await worktree.CommitsSinceAsync(c.DiffBase, ct) == 0)
            {
                return "There are no commits for this work yet.";
            }
        }

        if (c.MustContain is not null && !await worktree.ContainsAsync(c.MustContain, ct))
            return $"Branch {c.MustContain} is not merged into this branch yet.";

        if (c.TeamFolder is not null)
        {
            var prefix = c.TeamFolder.Length == 0 ? "" : c.TeamFolder + "/";
            var touched = (await worktree.ChangedSinceAsync(c.DiffBase, ct)).FirstOrDefault(f => f.StartsWith(prefix, StringComparison.Ordinal));
            if (touched is not null) return $"Your commits change {touched}: those are the team's own files. Undo that change in a new commit.";
        }
        return null;
    }

    /// <summary>A QA or review report whose first line is one of two verdicts (and pr.md when approving).</summary>
    public static string? Verdict(string report, string accept, string reject, string? requiredWhenAccepted = null)
    {
        var name = Path.GetFileName(report);
        if (!IsWritten(report)) return $"The report {name} does not exist.";
        var line = FirstLine.Of(ReadText(report));
        if (line == reject) return null;
        if (line != accept) return $"The first line of {name} must be exactly '{accept}' or '{reject}'.";
        return requiredWhenAccepted is null || IsWritten(requiredWhenAccepted)
            ? null
            : $"You approved but did not write {Path.GetFileName(requiredWhenAccepted)}.";
    }

    /// <summary>A read-only role must leave its branch where it was. If it did not, its commit is undone.</summary>
    public static async Task<string?> ReadOnlyAsync(IWorktree worktree, string head, CancellationToken ct)
    {
        if (await worktree.IsOnBranchAsync(ct) && await worktree.HeadAsync(ct) == head) return null;
        await worktree.RestoreAsync(head, ct);
        return ReadOnlyNudge;
    }
}

/// <param name="TeamFolder">The tool's folder to keep out of commits; null when ALLOW_TEAM_EDITS=1.</param>
internal sealed record DeveloperCheck(
    IWorktree Worktree,
    string Note,
    string NoteRelative,
    int Round,
    string HeadBefore,
    string DiffBase,
    string? MustContain,
    string? TeamFolder);
