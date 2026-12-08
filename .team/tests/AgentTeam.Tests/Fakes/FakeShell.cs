using AgentTeam.Core.Ports;

namespace AgentTeam.Tests.Fakes;

/// <summary>A shell that answers from a script: "the tests fail once, then pass".</summary>
public sealed class FakeShell : IShell
{
    readonly object _gate = new();

    /// <summary>Decides each run's result from the command and the directory. Default: passes.</summary>
    public Func<string, string, ShellEnd> Script { get; set; } = (_, _) => ShellEnd.Passed;

    public List<(string Command, string Directory)> Runs { get; } = [];

    public Task<ShellResult> RunAsync(string command, string directory, TimeSpan timeout, CancellationToken ct)
    {
        ShellEnd end;
        lock (_gate)
        {
            Runs.Add((command, directory));
            end = Script(command, directory);
        }
        return Task.FromResult(new ShellResult(end, $"output of {command}\n", TimeSpan.FromMilliseconds(1)));
    }

    /// <summary>Every run of <paramref name="command"/> fails <paramref name="times"/> times, then passes.</summary>
    public FakeShell FailsFirst(string command, int times)
    {
        var left = times;
        Script = (c, _) => c == command && left-- > 0 ? ShellEnd.Failed : ShellEnd.Passed;
        return this;
    }
}
