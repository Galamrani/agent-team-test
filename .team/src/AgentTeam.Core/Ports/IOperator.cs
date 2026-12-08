using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Ports;

/// <summary>You, to the core: you see progress, you get alerted, you approve the plan. The frontend implements it.</summary>
public interface IOperator
{
    /// <summary>A progress line: "[10:36:39] [t1/s1] QA PASS (round 1)".</summary>
    void Show(LogLine line);

    /// <summary>Something that doesn't stop anything, outside any task's log.</summary>
    void Warn(string message);

    /// <summary>Calls you: the bell and NOTIFY_CMD. (The "!! NEEDS YOU" line itself comes through <see cref="Show"/>.)</summary>
    Task AlertAsync(string message, CancellationToken ct);

    /// <summary>Asks you to approve the plan. No terminal → false (the run stops for review).</summary>
    Task<bool> ConfirmPlanAsync(Plan plan, CancellationToken ct);
}

/// <summary>One line of output. <paramref name="Tag"/> is t1 or t1/s1; a plain line has no time and no tag.</summary>
public sealed record LogLine(DateTime Time, string? Tag, string Text, bool Plain = false)
{
    public static LogLine Of(string text) => new(DateTime.Now, null, text, Plain: true);

    public string Render() => Plain ? Text
        : Tag is null ? $"[{Time:HH:mm:ss}] {Text}"
        : $"[{Time:HH:mm:ss}] [{Tag}] {Text}";
}
