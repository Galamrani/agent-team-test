using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;

namespace AgentTeam.Tests.Fakes;

/// <summary>
/// The agent team in a workflow test: every kind of turn answers from a script, and every call is recorded.
/// By default the planner plans s1, s2 and s3 (s3 after both), developers finish, QA passes, the reviewer approves.
/// </summary>
public sealed class ScriptedAgents : IAgentTeam
{
    readonly object _gate = new();

    public const string ThreeSubtasks = """
        {"summary":"three pieces","subtasks":[
         {"id":"s1","title":"first","description":"d","acceptance":["a"],"depends_on":[]},
         {"id":"s2","title":"second","description":"d","acceptance":["a"],"depends_on":[]},
         {"id":"s3","title":"third","description":"d","acceptance":["a"],"depends_on":["s1","s2"]}]}
        """;

    public Func<PlanJob, PlanTurn> Plan { get; set; } = _ => Planned(ThreeSubtasks);
    public Func<DevJob, int, Feedback?, DevTurn> Develop { get; set; } = (_, _, _) => new DevDone();
    public Func<DevJob, int, string?, QaTurn> Test { get; set; } = (_, _, _) => new QaPass();
    public Func<ReviewJob, int, ReviewTurn> Review { get; set; } = (_, _) => new ReviewApprove("Add the thing", "## What and why\nbecause\n");

    /// <summary>A pause inside every developer turn, so parallel loops overlap.</summary>
    public TimeSpan DevelopDelay { get; set; }

    public List<string> Calls { get; } = [];
    public List<DevJob> DevJobs { get; } = [];
    public List<PlanJob> PlanJobs { get; } = [];
    public List<ReviewJob> ReviewJobs { get; } = [];
    public List<(string Job, int Round, string? NoChange)> Tests { get; } = [];
    public List<Feedback?> Feedbacks { get; } = [];
    public List<string> Released { get; } = [];

    public bool StatusFieldUnrecognised => false;

    public static Planned Planned(string json) => new(PlanValidator.Check(json, 99).Plan!, json);

    public Task<PlanTurn> PlanAsync(PlanJob job, CancellationToken ct)
    {
        lock (_gate)
        {
            Calls.Add("plan");
            PlanJobs.Add(job);
        }
        return Task.FromResult(Plan(job));
    }

    public async Task<DevTurn> DevelopAsync(DevJob job, int round, Feedback? feedback, CancellationToken ct)
    {
        lock (_gate)
        {
            Calls.Add($"dev {job.Name} r{round}");
            DevJobs.Add(job);
            Feedbacks.Add(feedback);
        }
        if (DevelopDelay > TimeSpan.Zero) await Task.Delay(DevelopDelay, ct);
        var turn = Develop(job, round, feedback);
        if (turn is DevDone && job.Worktree is FakeWorktree worktree) worktree.Commit($"src/{job.Name}.txt");
        return turn;
    }

    public Task<QaTurn> TestAsync(DevJob job, int round, string? noChangeReason, CancellationToken ct)
    {
        lock (_gate)
        {
            Calls.Add($"qa {job.Name} r{round}");
            Tests.Add((job.Name, round, noChangeReason));
        }
        return Task.FromResult(Test(job, round, noChangeReason));
    }

    public Task<ReviewTurn> ReviewAsync(ReviewJob job, int round, CancellationToken ct)
    {
        lock (_gate)
        {
            Calls.Add($"review r{round}");
            ReviewJobs.Add(job);
        }
        return Task.FromResult(Review(job, round));
    }

    public Task<ProbeResult> ProbeAsync(Core.RoleSetup setup, int number, string directory, Action started, CancellationToken ct)
    {
        started();
        return Task.FromResult(ProbeResult.Answered);
    }

    public Task ReleaseAsync(IReadOnlyList<string> agents, CancellationToken ct)
    {
        lock (_gate) Released.AddRange(agents);
        return Task.CompletedTask;
    }

    public int Count(string prefix)
    {
        lock (_gate) return Calls.Count(c => c.StartsWith(prefix, StringComparison.Ordinal));
    }
}
