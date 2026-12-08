using System.Globalization;
using AgentTeam.Adapters.Shared;

namespace AgentTeam.Adapters.SourceControl.Git;

/// <summary>`git -C &lt;dir&gt; …`, with small helpers for the answers the adapter reads.</summary>
internal static class Git
{
    public static Task<ProcessResult> RunAsync(string directory, CancellationToken ct, params string[] arguments) =>
        ProcessRunner.RunAsync("git", ["-C", directory, .. arguments], ct: ct);

    public static async Task<string> OutputAsync(string directory, CancellationToken ct, params string[] arguments) =>
        (await RunAsync(directory, ct, arguments)).Output.Trim();

    public static async Task<bool> SucceedsAsync(string directory, CancellationToken ct, params string[] arguments) =>
        (await RunAsync(directory, ct, arguments)).Succeeded;

    public static async Task<int> CountAsync(string directory, CancellationToken ct, params string[] arguments) =>
        int.TryParse(await OutputAsync(directory, ct, arguments), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>Changed and untracked paths from `status --porcelain` (the path starts at column 4).</summary>
    public static async Task<IReadOnlyList<string>> UncommittedAsync(string directory, CancellationToken ct) =>
        (await RunAsync(directory, ct, "status", "--porcelain")).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Length > 3 ? line[3..] : line)
            .ToList();
}
