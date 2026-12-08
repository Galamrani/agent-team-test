using System.Diagnostics;
using AgentTeam.Adapters.Shared;
using AgentTeam.Core.Ports;

namespace AgentTeam.Adapters.Shell;

/// <summary>
/// Runs your TEST_CMD and SETUP_CMD with bash, stdout and stderr together, with CI=true (most test runners skip
/// watch mode) and no input. At the time limit, or on Ctrl+C, the whole process tree is killed. A process that
/// detaches itself (a daemon, a container) survives the kill: that is a documented limit.
/// </summary>
public sealed class BashShell : IShell
{
    static readonly Dictionary<string, string> Ci = new() { ["CI"] = "true" };

    public async Task<ShellResult> RunAsync(string command, string directory, TimeSpan timeout, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var result = await ProcessRunner.RunAsync("bash", ["-c", "exec bash -c \"$1\" 2>&1", "team", command], directory, timeout, Ci, ct: ct);
        var end = result.TimedOut ? ShellEnd.TimedOut : result.ExitCode == 0 ? ShellEnd.Passed : ShellEnd.Failed;
        return new ShellResult(end, result.Output + result.Error, clock.Elapsed);
    }
}
