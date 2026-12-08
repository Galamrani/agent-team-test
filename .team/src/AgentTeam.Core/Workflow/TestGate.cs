using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// The tool's own test run (TEST_CMD): it never trusts an agent's word that tests pass. The worktree is put back
/// at its commit afterwards, so test leftovers never reach a commit. SERIAL_TESTS=1: one run at a time.
/// </summary>
public sealed class TestGate(IShell shell, ProjectSettings project) : IDisposable
{
    readonly SemaphoreSlim _serial = new(1, 1);

    public bool IsConfigured => project.TestCommand.Length > 0;

    /// <summary>The result, or null when no TEST_CMD is set (the gate passes).</summary>
    public async Task<ShellResult?> RunAsync(IWorktree worktree, CancellationToken ct)
    {
        if (!IsConfigured) return null;
        var head = await worktree.HeadAsync(ct);
        ShellResult result;
        if (project.SerialTests) await _serial.WaitAsync(ct);
        try
        {
            result = await shell.RunAsync(project.TestCommand, worktree.Path, project.TestTimeout, ct);
        }
        finally
        {
            if (project.SerialTests) _serial.Release();
        }
        await worktree.RestoreAsync(head, ct);
        return result.End == ShellEnd.TimedOut
            ? result with { Output = WithEnd(result.Output, $"stopped after {project.TestTimeoutMinutes} min (TEST_TIMEOUT_MIN)") }
            : result;
    }

    internal static string WithEnd(string output, string line) =>
        output.Length == 0 || output.EndsWith('\n') ? $"{output}{line}\n" : $"{output}\n{line}\n";

    public void Dispose() => _serial.Dispose();
}

/// <summary>Runs SETUP_CMD once in every new worktree, with its own time limit; the output goes to logs/.</summary>
public sealed class WorktreeSetup(IShell shell, ProjectSettings project)
{
    public static string LogName(IWorktree worktree) => $"setup-{worktree.Name}.log";

    public async Task<bool> RunAsync(Run run, IWorktree worktree, string tag, CancellationToken ct)
    {
        var command = project.SetupCommand;
        if (command.Length == 0) return true;
        run.Log.Info(tag, $"setup in {worktree.Name}: {command}");
        var result = await shell.RunAsync(command, worktree.Path, project.SetupTimeout, ct);
        var output = result.End == ShellEnd.TimedOut
            ? TestGate.WithEnd(result.Output, $"stopped after {project.SetupTimeoutMinutes} min (SETUP_TIMEOUT_MIN)")
            : result.Output;
        await run.Folder.SaveLogAsync(LogName(worktree), output, ct);
        return result.Passed;
    }
}
