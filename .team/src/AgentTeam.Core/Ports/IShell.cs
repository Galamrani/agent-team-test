namespace AgentTeam.Core.Ports;

/// <summary>Runs your TEST_CMD and SETUP_CMD within a time limit.</summary>
public interface IShell
{
    /// <summary>Runs a shell command line in a directory; stdout and stderr together; killed with its children at the limit.</summary>
    Task<ShellResult> RunAsync(string command, string directory, TimeSpan timeout, CancellationToken ct);
}

public enum ShellEnd { Passed, Failed, TimedOut }

public sealed record ShellResult(ShellEnd End, string Output, TimeSpan Took)
{
    public bool Passed => End == ShellEnd.Passed;
}
