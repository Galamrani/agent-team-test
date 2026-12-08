using System.Globalization;
using AgentTeam.Adapters.Shared;
using AgentTeam.Core;

namespace AgentTeam.Adapters.Config;

/// <summary>
/// The settings, in three layers where the last one that sets a key wins (SPEC.md §5.1): config.sh (committed),
/// config.local.sh (personal, optional), the environment. The files stay plain bash: bash evaluates them and prints
/// every variable they set, so a new adapter reads its own keys without touching this loader.
/// Not a port: only the composition root uses it.
/// </summary>
public sealed class ConfigSh
{
    // Sources config.sh, notes which variables it set, sources config.local.sh, then prints every variable the
    // files set, NUL-separated. Works with bash 3.2 (macOS).
    const string Script = """
        __team_before=" $(compgen -v | tr '\n' ' ') "
        if [ -f "$1" ]; then . "$1" >/dev/null || exit 3; fi
        for __team_v in $(compgen -v); do
          case "$__team_before" in *" $__team_v "*) continue ;; esac
          case "$__team_v" in __team_*) continue ;; esac
          printf 'S\0%s\0' "$__team_v"
        done
        if [ -f "$2" ]; then . "$2" >/dev/null || exit 4; fi
        for __team_v in $(compgen -v); do
          case "$__team_before" in *" $__team_v "*) continue ;; esac
          case "$__team_v" in __team_*) continue ;; esac
          printf 'V\0%s\0%s\0' "$__team_v" "${!__team_v}"
        done
        """;

    static readonly string[] SecretSuffixes = ["_TOKEN", "_SECRET", "_PASSWORD"];

    readonly IReadOnlyDictionary<string, string> _files;
    readonly Func<string, string?> _environment;

    public ConfigSh(IReadOnlyDictionary<string, string> fileValues, IReadOnlyList<string> setByConfigSh, Func<string, string?>? environment = null)
    {
        _files = fileValues;
        SetByConfigSh = setByConfigSh;
        _environment = environment ?? Environment.GetEnvironmentVariable;
    }

    /// <summary>The variables config.sh itself sets (the secrets check looks at these).</summary>
    public IReadOnlyList<string> SetByConfigSh { get; }

    public static async Task<ConfigSh> LoadAsync(string teamDirectory, CancellationToken ct)
    {
        var configSh = Path.Combine(teamDirectory, "config.sh");
        var local = Path.Combine(teamDirectory, "config.local.sh");
        var minimal = new Dictionary<string, string>();
        foreach (var key in new[] { "PATH", "HOME", "USER" })
            if (Environment.GetEnvironmentVariable(key) is { } value) minimal[key] = value;

        var result = await ProcessRunner.RunAsync("bash", ["-c", Script, "config", configSh, local], teamDirectory,
                                                  environment: minimal, cleanEnvironment: true, ct: ct);
        if (result.ExitCode == 127) throw new TeamException("bash is not installed");
        if (!result.Succeeded)
            throw new TeamException($"could not read {(result.ExitCode == 4 ? local : configSh)}: {result.Error.Trim()}");

        var values = new Dictionary<string, string>();
        var setByConfigSh = new List<string>();
        var parts = result.Output.Split('\0');
        for (var i = 0; i < parts.Length - 1;)
        {
            if (parts[i] == "S") { setByConfigSh.Add(parts[i + 1]); i += 2; }
            else if (parts[i] == "V" && i + 2 < parts.Length) { values[parts[i + 1]] = parts[i + 2]; i += 3; }
            else i++;
        }
        return new ConfigSh(values, setByConfigSh);
    }

    /// <summary>The environment variable if it is set, else the files' value, else null.</summary>
    public string? Get(string key) => _environment(key) ?? _files.GetValueOrDefault(key);

    public string Get(string key, string fallback) => Get(key) ?? fallback;

    /// <summary>A number; one that doesn't parse falls back to the default.</summary>
    public int Number(string key, int fallback) =>
        int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;

    /// <summary>1 = on, anything else = off.</summary>
    public bool Flag(string key, bool fallback) => Get(key) is { } raw ? raw == "1" : fallback;

    /// <summary>The typed settings the core uses (no adapter's keys).</summary>
    public Settings ToSettings(string teamFolder)
    {
        var d = Settings.Defaults(teamFolder);
        return new Settings(
            d.Project with
            {
                BaseBranch = Get("BASE_BRANCH", d.Project.BaseBranch),
                SetupCommand = Get("SETUP_CMD", d.Project.SetupCommand),
                SetupTimeoutMinutes = Number("SETUP_TIMEOUT_MIN", d.Project.SetupTimeoutMinutes),
                TestCommand = Get("TEST_CMD", d.Project.TestCommand),
                TestTimeoutMinutes = Number("TEST_TIMEOUT_MIN", d.Project.TestTimeoutMinutes),
                SerialTests = Flag("SERIAL_TESTS", d.Project.SerialTests),
                Guidelines = Get("GUIDELINES") is { } files ? files.Split(' ', StringSplitOptions.RemoveEmptyEntries) : d.Project.Guidelines,
                AllowTeamEdits = Flag("ALLOW_TEAM_EDITS", d.Project.AllowTeamEdits),
            },
            new RoleSettings(Role("PLANNER"), Role("DEV"), Role("QA"), Role("REVIEWER")),
            new Limits
            {
                MaxSubtasks = Number("MAX_SUBTASKS", d.Limits.MaxSubtasks),
                MaxParallel = Math.Max(1, Number("MAX_PARALLEL", d.Limits.MaxParallel)),
                MaxQaRounds = Number("MAX_QA_ROUNDS", d.Limits.MaxQaRounds),
                MaxReviewRounds = Number("MAX_REVIEW_ROUNDS", d.Limits.MaxReviewRounds),
                TurnTimeoutMinutes = Number("TURN_TIMEOUT_MIN", d.Limits.TurnTimeoutMinutes),
                Nudges = Number("NUDGES", d.Limits.Nudges),
            },
            new Gates
            {
                ApprovePlan = Flag("APPROVE_PLAN", d.Gates.ApprovePlan),
                OpenPullRequest = Flag("OPEN_PR", d.Gates.OpenPullRequest),
                DraftPullRequest = Flag("PR_DRAFT", d.Gates.DraftPullRequest),
                Remote = Get("REMOTE", d.Gates.Remote),
                NotifyCommand = Get("NOTIFY_CMD", d.Gates.NotifyCommand),
            })
        {
            SecretsInConfigSh = SetByConfigSh.Where(k => SecretSuffixes.Any(s => k.EndsWith(s, StringComparison.Ordinal))).ToList(),
        };
    }

    RoleSetup Role(string prefix) => new(Get(prefix + "_KIND", "claude"), Get(prefix + "_ARGS", ""));
}
