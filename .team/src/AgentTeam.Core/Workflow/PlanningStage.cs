using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// The planner splits the task into subtasks (SPEC.md §7.4). A valid plan.json from an earlier attempt is reused.
/// A plan with a "BLOCKED:" subtask means the planner has questions for you.
/// </summary>
public sealed class PlanningStage(Settings settings, IAgentTeam agents)
{
    public async Task<Outcome> RunAsync(Run run, CancellationToken ct)
    {
        if (run.State.Stage != Stage.Planning) return Outcome.Done();
        var json = await run.Folder.LoadPlanAsync(ct);
        var check = PlanValidator.Check(json, settings.Limits.MaxSubtasks);

        if (!check.IsValid)
        {
            var planner = Names.Planner(run.Slug);
            run.Log.Info(run.Tag, $"planning → {planner}");
            var answers = run.State.AnswersFor(Names.PlanJob);
            var turn = await agents.PlanAsync(new PlanJob(run.TaskWorktree!, Join(answers)), ct);
            if (answers.Count > 0) await run.UpdateAsync(s => s.WithAnswersDelivered(Names.PlanJob), ct);
            if (run.NoteTurn(planner, turn)) return run.AgentsDownOutcome;
            switch (turn)
            {
                case Planned planned:
                    json = planned.Json;
                    check = new PlanCheck(planned.Plan, null);
                    await run.Folder.SavePlanAsync(json, ct);
                    break;
                case PlanFailed failed:
                    return Outcome.Blocked($"the planner did not finish: {failed.Why}");
                default:
                    return Outcome.Blocked($"{planner} produced nothing (usage limit or login?): check its tab, then team run {run.Id} again");
            }
        }

        var plan = check.Plan!;
        if (plan.Question is { } question)
        {
            var message = $"the planner needs answers before it can plan {run.Id}: {question.Description} {run.AnswerHint(null)}";
            await run.Log.AlertAsync(run.Tag, message, ct);
            await run.Folder.SetPlanAsideAsync(json!, ct);
            return Outcome.Blocked(message, Names.PlanJob);
        }

        Show(run, plan);
        await run.UpdateAsync(s => s.WithPlan(plan) with { Stage = Stage.AwaitingApproval }, ct);
        return Outcome.Done();
    }

    public static void Show(Run run, Plan plan)
    {
        run.Log.Info(run.Tag, $"plan: {plan.Summary}");
        foreach (var line in plan.Outline()) run.Log.Plain(line);
        run.PlanShown = true;
    }

    internal static string? Join(IReadOnlyList<Answer> answers) =>
        answers.Count == 0 ? null : string.Join(" ", answers.Select(a => a.Text.Trim()));
}
