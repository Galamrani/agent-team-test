using System.Text.RegularExpressions;

namespace AgentTeam.Core.Domain;

/// <summary>
/// The first-line protocol agents answer with. Only these lines are read, never the agent's chat output.
/// </summary>
public static partial class FirstLine
{
    public const string Done = "STATUS: DONE";
    public const string NoChange = "STATUS: NO_CHANGE";
    public const string Blocked = "STATUS: BLOCKED";
    public const string Pass = "VERDICT: PASS";
    public const string Fail = "VERDICT: FAIL";
    public const string Approve = "VERDICT: APPROVE";
    public const string Changes = "VERDICT: CHANGES";

    /// <summary>
    /// The first non-blank line, without markdown decoration: leading #, *, &gt; and spaces, trailing * and spaces.
    /// So "**VERDICT: PASS**  " reads as "VERDICT: PASS". Empty when there is none.
    /// </summary>
    public static string Of(string? text) => Lines(text).FirstOrDefault() is { } line ? Clean(line) : "";

    /// <summary>Up to <paramref name="count"/> non-blank lines after the first non-blank one, joined with spaces.</summary>
    public static string After(string? text, int count = 5) => string.Join(" ", Lines(text).Skip(1).Take(count).Select(l => l.Trim()));

    /// <summary>Every line after the first non-blank one (the PR body after its title line).</summary>
    public static string Rest(string? text)
    {
        var lines = (text ?? "").Replace("\r", "", StringComparison.Ordinal).Split('\n');
        var first = Array.FindIndex(lines, l => l.Trim().Length > 0);
        return first < 0 ? "" : string.Join("\n", lines.Skip(first + 1));
    }

    static IEnumerable<string> Lines(string? text) =>
        (text ?? "").Replace("\r", "", StringComparison.Ordinal).Split('\n').Where(l => l.Trim().Length > 0);

    static string Clean(string line) => TrailingDecoration().Replace(LeadingDecoration().Replace(line, ""), "");

    [GeneratedRegex(@"^[#*>\s]+")] private static partial Regex LeadingDecoration();
    [GeneratedRegex(@"[*\s]+$")] private static partial Regex TrailingDecoration();
}
