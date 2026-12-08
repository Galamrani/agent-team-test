using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTeam.Core.Domain;

/// <summary>A plan, or what is wrong with it, phrased as an instruction (it is sent to the planner as a nudge).</summary>
public sealed record PlanCheck(Plan? Plan, string? Problem)
{
    public bool IsValid => Plan is not null;
}

/// <summary>Reads plan.json leniently and checks every rule of SPEC.md §6.3. Pure: it is handed the text.</summary>
public static partial class PlanValidator
{
    public const string Missing = "The plan file plan.json does not exist.";
    public const string NotJson = "The plan file is not valid JSON.";
    public const string Schema = "The plan does not match the schema (ids s1,s2..., title, description, non-empty acceptance, depends_on).";
    public const string BadReferences = "Subtask ids must be unique and depends_on may only name other subtasks in the plan.";

    static readonly JsonSerializerOptions Lenient = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    public static PlanCheck Check(string? json, int maxSubtasks)
    {
        if (string.IsNullOrWhiteSpace(json)) return Fail(Missing);
        try
        {
            using (JsonDocument.Parse(json)) { }
        }
        catch (JsonException) { return Fail(NotJson); }

        RawPlan? raw;
        try { raw = JsonSerializer.Deserialize<RawPlan>(json, Lenient); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException) { return Fail(Schema); }

        if (raw?.Subtasks is not { Count: > 0 } subtasks) return Fail(Schema);
        foreach (var s in subtasks)
        {
            if (s is null || s.Id is null || !SubtaskId().IsMatch(s.Id) || string.IsNullOrEmpty(s.Title)
                || s.Description is null || s.Acceptance is not { Count: > 0 })
                return Fail(Schema);
        }

        var ids = subtasks.Select(s => s!.Id!).ToList();
        var badReference = subtasks.Any(s => (s!.DependsOn ?? []).Any(d => d == s.Id || !ids.Contains(d)));
        if (ids.Distinct().Count() != ids.Count || badReference) return Fail(BadReferences);

        var plan = new Plan(raw.Summary ?? "", subtasks
            .Select(s => new PlannedSubtask(s!.Id!, s.Title!, s.Description!, s.Acceptance!, s.Files ?? [], s.DependsOn ?? []))
            .ToList());
        if (FindCycle(plan) is { } cycle) return Fail(CycleSentence(cycle));
        if (plan.Subtasks.Count > maxSubtasks) return Fail($"The plan has {plan.Subtasks.Count} subtasks; the limit is {maxSubtasks}.");
        return new PlanCheck(plan, null);
    }

    /// <summary>The first dependency cycle, in plan order, as a path that ends where it starts (s2, s3, s2).</summary>
    internal static IReadOnlyList<string>? FindCycle(Plan plan)
    {
        var dependsOn = plan.Subtasks.ToDictionary(s => s.Id, s => s.DependsOn);
        var done = new HashSet<string>();
        var path = new List<string>();

        IReadOnlyList<string>? Visit(string id)
        {
            var at = path.IndexOf(id);
            if (at >= 0) return [.. path.Skip(at), id];
            if (!done.Add(id)) return null;
            path.Add(id);
            foreach (var next in dependsOn[id])
                if (Visit(next) is { } cycle) return cycle;
            path.RemoveAt(path.Count - 1);
            return null;
        }

        foreach (var subtask in plan.Subtasks)
            if (Visit(subtask.Id) is { } cycle) return cycle;
        return null;
    }

    static string CycleSentence(IReadOnlyList<string> cycle)
    {
        var members = cycle.Take(cycle.Count - 1).ToList();
        var who = members.Count == 1 ? members[0] : string.Join(", ", members.Take(members.Count - 1)) + " and " + members[^1];
        return $"Subtasks {who} depend on each other: {string.Join(" → ", cycle)}. Order them, or merge them into one subtask.";
    }

    static PlanCheck Fail(string problem) => new(null, problem);

    [GeneratedRegex("^s[0-9]+$")] private static partial Regex SubtaskId();

    // The file as an agent writes it: everything optional, checked above.
    sealed class RawPlan
    {
        public string? Summary { get; set; }
        public List<RawSubtask?>? Subtasks { get; set; }
    }

    sealed class RawSubtask
    {
        public string? Id { get; set; }
        public string? Title { get; set; }
        public string? Description { get; set; }
        public List<string>? Acceptance { get; set; }
        public List<string>? Files { get; set; }
        public List<string>? DependsOn { get; set; }
    }
}
