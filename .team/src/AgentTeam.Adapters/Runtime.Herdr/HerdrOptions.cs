using System.Globalization;

namespace AgentTeam.Adapters.Runtime.Herdr;

/// <summary>The herdr adapter's own settings, read from the loaded config like any adapter reads its keys.</summary>
/// <param name="NeedsYouMaxMinutes">Longest wait for you at an agent's prompt; 0 = no limit.</param>
/// <param name="StartTimeoutMs">How long `herdr agent start` waits for an agent to be ready.</param>
/// <param name="BlockPollSeconds">How often a blocked agent is checked again.</param>
public sealed record HerdrOptions(int NeedsYouMaxMinutes = 0, int StartTimeoutMs = 60_000, int BlockPollSeconds = 15)
{
    /// <param name="get">Looks up a setting (environment, then config.local.sh, then config.sh).</param>
    public static HerdrOptions From(Func<string, string?> get)
    {
        var d = new HerdrOptions();
        return new HerdrOptions(
            Number(get("NEEDS_YOU_MAX_MIN"), d.NeedsYouMaxMinutes),
            Number(get("START_TIMEOUT_MS"), d.StartTimeoutMs),
            Number(get("BLOCK_POLL_S"), d.BlockPollSeconds));
    }

    public TimeSpan BlockPoll => TimeSpan.FromSeconds(Math.Max(0, BlockPollSeconds));

    static int Number(string? raw, int fallback) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
}
