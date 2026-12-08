using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Adapters.Shared;

namespace AgentTeam.Adapters.Runtime.Herdr;

/// <summary>What herdr says an agent is doing.</summary>
internal enum AgentState
{
    NoReply,        // herdr printed nothing (the wait timed out, or herdr is gone)
    Unrecognized,   // herdr replied, but without a status field this code knows
    Idle, Done, Working, Blocked, Unknown,
    Other,
}

internal sealed record AgentReply(bool Succeeded, string Raw, AgentState State);

/// <summary>The herdr CLI calls (SPEC.md §10). herdr answers every call with JSON; names here are herdr's names.</summary>
internal static class HerdrCli
{
    public const string BlockedError = "agent_blocked";

    public static Task<ProcessResult> RunAsync(IEnumerable<string> arguments, CancellationToken ct) => ProcessRunner.RunAsync("herdr", arguments, ct: ct);

    public static async Task<bool> AnswersAsync(CancellationToken ct) => (await RunAsync(["agent", "list"], ct)).Succeeded;

    public static async Task<(string? Id, string Detail)> CreateWorkspaceAsync(string directory, string label, CancellationToken ct)
    {
        var result = await RunAsync(["workspace", "create", "--cwd", directory, "--label", label, "--no-focus"], ct);
        return (Field(result.Output, "result", "workspace", "workspace_id"), result.Detail);
    }

    /// <summary>Opens a labelled tab; returns the pane id of its shell and the tab id.</summary>
    public static async Task<(string? Pane, string? Tab, string Detail)> CreateTabAsync(string workspace, string directory, string label, CancellationToken ct)
    {
        var result = await RunAsync(["tab", "create", "--workspace", workspace, "--cwd", directory, "--label", label, "--no-focus"], ct);
        return (Field(result.Output, "result", "root_pane", "pane_id"), Field(result.Output, "result", "tab", "tab_id"), result.Detail);
    }

    public static Task<ProcessResult> CloseWorkspaceAsync(string workspace, CancellationToken ct) => RunAsync(["workspace", "close", workspace], ct);

    public static Task<ProcessResult> CloseTabAsync(string tab, CancellationToken ct) => RunAsync(["tab", "close", tab], ct);

    public static async Task<AgentReply> GetAsync(string agent, CancellationToken ct)
    {
        var result = await RunAsync(["agent", "get", agent], ct);
        return new AgentReply(result.Succeeded, result.Output.Trim(), Parse(result.Output));
    }

    public static Task<ProcessResult> StartAsync(string agent, string kind, IReadOnlyList<string> arguments, string pane, int timeoutMs, CancellationToken ct)
    {
        string[] start = ["agent", "start", agent, "--kind", kind, "--pane", pane, "--timeout", Ms(timeoutMs)];
        return RunAsync(arguments.Count > 0 ? [.. start, "--", .. arguments] : start, ct);
    }

    /// <summary>Types a message into the agent and waits (up to 2 minutes) until it is no longer working on it.</summary>
    public static Task<ProcessResult> PromptAsync(string agent, string message, CancellationToken ct) =>
        RunAsync(["agent", "prompt", agent, message, "--wait", "--until", "idle", "--until", "done", "--until", "blocked", "--timeout", "120000"], ct);

    public static async Task<AgentReply> WaitAsync(string agent, int timeoutMs, IEnumerable<string> states, CancellationToken ct)
    {
        var arguments = new List<string> { "agent", "wait", agent };
        foreach (var state in states) arguments.AddRange(["--until", state]);
        arguments.AddRange(["--timeout", Ms(timeoutMs)]);
        var result = await RunAsync(arguments, ct);
        return new AgentReply(result.Succeeded, result.Output.Trim(), Parse(result.Output));
    }

    /// <summary>The status at result.agent.agent_status, else .status, else .state (also directly under result).</summary>
    internal static AgentState Parse(string reply)
    {
        if (reply.Trim().Length == 0) return AgentState.NoReply;
        try
        {
            var result = JsonNode.Parse(reply)?["result"];
            var agent = result is JsonObject r && r["agent"] is JsonObject a ? a : result as JsonObject;
            var status = (agent?["agent_status"] ?? agent?["status"] ?? agent?["state"])?.GetValue<string>();
            return status switch
            {
                null => AgentState.Unrecognized,
                "idle" => AgentState.Idle,
                "done" => AgentState.Done,
                "working" => AgentState.Working,
                "blocked" => AgentState.Blocked,
                "unknown" => AgentState.Unknown,
                _ => AgentState.Other,
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return AgentState.NoReply;
        }
    }

    static string? Field(string json, params string[] path)
    {
        try
        {
            var node = JsonNode.Parse(json);
            foreach (var key in path) node = node?[key];
            var value = node?.GetValue<string>();
            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    static string Ms(int milliseconds) => milliseconds.ToString(CultureInfo.InvariantCulture);
}
