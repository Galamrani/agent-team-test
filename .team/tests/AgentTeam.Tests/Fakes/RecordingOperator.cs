using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Tests.Fakes;

/// <summary>You, in a test: records what you were shown and asked; answers the plan question with <see cref="Approve"/>.</summary>
public sealed class RecordingOperator : IOperator
{
    readonly object _gate = new();

    public List<string> Lines { get; } = [];
    public List<string> Alerts { get; } = [];
    public List<string> Warnings { get; } = [];
    public bool Approve { get; set; }
    public int Questions { get; private set; }

    public string Output
    {
        get
        {
            lock (_gate) return string.Join("\n", Lines);
        }
    }

    public void Show(LogLine line)
    {
        lock (_gate) Lines.Add(line.Render());
    }

    public void Warn(string message)
    {
        lock (_gate) Warnings.Add(message);
    }

    public Task AlertAsync(string message, CancellationToken ct)
    {
        lock (_gate) Alerts.Add(message);
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmPlanAsync(Plan plan, CancellationToken ct)
    {
        Questions++;
        return Task.FromResult(Approve);
    }
}
