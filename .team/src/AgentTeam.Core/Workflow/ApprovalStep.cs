using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Core.Workflow;

/// <summary>
/// Waits for your OK on the plan (SPEC.md §7.5), unless APPROVE_PLAN=0, --yes, or you approved it before. Your
/// edits to plan.json count: it is read again and checked before the developers start.
/// </summary>
public sealed class ApprovalStep(Settings settings, IAgentTeam agents, IOperator human)
{
    public async Task<Outcome> RunAsync(Run run, bool approved, CancellationToken ct)
    {
        if (run.State.Stage != Stage.AwaitingApproval) return Outcome.Done();
        var max = settings.Limits.MaxSubtasks;
        var check = PlanValidator.Check(await run.Folder.LoadPlanAsync(ct), max);

        if (settings.Gates.ApprovePlan && !approved && !run.State.PlanApproved)
        {
            if (!run.PlanShown && check.Plan is { } shown) PlanningStage.Show(run, shown);
            if (!await human.ConfirmPlanAsync(check.Plan ?? new Plan("", []), ct))
            {
                run.Log.Info(run.Tag, $"stopped for plan review. Edit {run.Folder.Location}/plan.json if you like, then: team run {run.Id} --yes");
                return Outcome.Paused($"the plan waits for your OK (team run {run.Id} --yes)");
            }
            check = PlanValidator.Check(await run.Folder.LoadPlanAsync(ct), max);
        }

        if (check.Plan is not { } plan)
            return Outcome.Blocked($"plan.json is not valid: {check.Problem} Fix it, then: team run {run.Id} --yes");

        await run.UpdateAsync(s => (s.NoSubtaskStarted ? s.WithPlan(plan) : s) with { PlanApproved = true, Stage = Stage.Building }, ct);
        await agents.ReleaseAsync([Names.Planner(run.Slug)], ct);
        return Outcome.Done();
    }
}
