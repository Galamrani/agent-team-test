using AgentTeam.Core.Agents;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// Timestamped, tagged lines to your screen and to run.log, one line at a time even from parallel loops.
/// Raw command output goes to run.log only. Alerts always reach both.
/// </summary>
public sealed class RunLog(IOperator human, IRunFolder? folder, bool screen = true) : IAgentLog
{
    readonly object _gate = new();

    /// <summary>"[10:36:39] [t1/s1] QA PASS (round 1)".</summary>
    public void Info(string? tag, string message) => Write(new LogLine(DateTime.Now, tag, message), screen);

    /// <summary>A line as it is, without time or tag (the plan's outline, the summary).</summary>
    public void Plain(string text) => Write(LogLine.Of(text), screen);

    public void Raw(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || folder is null) return;
        lock (_gate) folder.AppendRunLog(text.EndsWith('\n') ? text : text + "\n");
    }

    public async Task AlertAsync(string? tag, string message, CancellationToken ct)
    {
        Write(new LogLine(DateTime.Now, tag, "!! NEEDS YOU: " + message), toScreen: true);
        await human.AlertAsync(message, ct);
    }

    void Write(LogLine line, bool toScreen)
    {
        lock (_gate)
        {
            if (toScreen) human.Show(line);
            folder?.AppendRunLog(line.Render() + "\n");
        }
    }
}
