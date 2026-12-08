namespace AgentTeam.Core;

/// <summary>
/// The settings the core itself uses, typed (SPEC.md §5). Adapters read their own keys (herdr: HerdrOptions),
/// so a new adapter never adds keys here.
/// </summary>
public sealed record Settings(ProjectSettings Project, RoleSettings Roles, Limits Limits, Gates Gates)
{
    /// <summary>Keys ending in _TOKEN, _SECRET or _PASSWORD that the committed config.sh sets (team doctor FAILs).</summary>
    public IReadOnlyList<string> SecretsInConfigSh { get; init; } = [];

    /// <summary>The defaults of SPEC.md §5.2, for a tool folder at <paramref name="teamFolder"/>.</summary>
    public static Settings Defaults(string teamFolder = ".team") => new(
        new ProjectSettings(teamFolder),
        new RoleSettings(new("claude"), new("claude"), new("claude"), new("claude")),
        new Limits(),
        new Gates());
}

/// <param name="TeamFolder">The tool's folder relative to the repository root, e.g. ".team" ("" when the tool is the repository).</param>
public sealed record ProjectSettings(string TeamFolder)
{
    public string BaseBranch { get; init; } = "";
    public string SetupCommand { get; init; } = "";
    public int SetupTimeoutMinutes { get; init; } = 30;
    public string TestCommand { get; init; } = "";
    public int TestTimeoutMinutes { get; init; } = 20;
    public bool SerialTests { get; init; }
    public IReadOnlyList<string> Guidelines { get; init; } = ["AGENTS.md", "CLAUDE.md", "CONTRIBUTING.md"];
    public bool AllowTeamEdits { get; init; }

    public TimeSpan SetupTimeout => TimeSpan.FromMinutes(SetupTimeoutMinutes);
    public TimeSpan TestTimeout => TimeSpan.FromMinutes(TestTimeoutMinutes);

    /// <summary>A path inside the tool folder, relative to the repository root: ".team/tasks.json".</summary>
    public string InTeamFolder(string relative) => TeamFolder.Length == 0 ? relative : $"{TeamFolder}/{relative}";
}

/// <summary>Which agent plays a role (any kind herdr supports) and its CLI arguments (split on spaces, no quoting).</summary>
public sealed record RoleSetup(string Kind, string Args = "")
{
    public IReadOnlyList<string> ArgumentList => Args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

public sealed record RoleSettings(RoleSetup Planner, RoleSetup Developer, RoleSetup Tester, RoleSetup Reviewer)
{
    public IEnumerable<RoleSetup> All => [Planner, Developer, Tester, Reviewer];
}

public sealed record Limits
{
    public int MaxSubtasks { get; init; } = 5;
    public int MaxParallel { get; init; } = 2;
    public int MaxQaRounds { get; init; } = 3;
    public int MaxReviewRounds { get; init; } = 3;
    public int TurnTimeoutMinutes { get; init; } = 45;
    public int Nudges { get; init; } = 2;

    public TimeSpan TurnTimeout => TimeSpan.FromMinutes(TurnTimeoutMinutes);
}

public sealed record Gates
{
    public bool ApprovePlan { get; init; } = true;
    public bool OpenPullRequest { get; init; } = true;
    public bool DraftPullRequest { get; init; }
    public string Remote { get; init; } = "origin";
    public string NotifyCommand { get; init; } = "";
}

/// <summary>
/// The text of the files every assignment carries: the role files and docs/GUIDELINES.md of the main checkout's tool
/// folder (never a worktree's copy). Empty when a file is missing.
/// </summary>
public sealed record TeamTexts(string Planner, string Developer, string Tester, string Reviewer, string Guidelines)
{
    public static TeamTexts Empty => new("", "", "", "", "");
}
