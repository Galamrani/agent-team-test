using System.Text.RegularExpressions;

namespace AgentTeam.Tests.Architecture;

/// <summary>The layering rules of SPEC.md §16 and ARCHITECTURE.md §4, by scanning the sources.</summary>
public partial class LayeringTests
{
    static readonly string Src = FindSrc();

    static string FindSrc()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var src = Path.Combine(dir.FullName, "src", "AgentTeam.Core");
            if (Directory.Exists(src)) return Path.Combine(dir.FullName, "src");
        }
        throw new InvalidOperationException("src/ not found");
    }

    static IEnumerable<(string File, string Code)> Sources(string project, string? folder = null)
    {
        var root = Path.Combine(Src, project, folder ?? "");
        return Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(Src, f), WithoutComments(File.ReadAllText(f))));
    }

    static string WithoutComments(string code) => LineComment().Replace(code, "");

    [Fact]
    public void TheCoreNeverTouchesTheConsoleOrStartsAProcess()
    {
        var offenders = Sources("AgentTeam.Core").Where(s => ConsoleOrProcess().IsMatch(s.Code)).Select(s => s.File).ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void OnlyTheAgentsModuleUsesFiles()
    {
        var offenders = Sources("AgentTeam.Core")
            .Where(s => !s.File.Contains($"{Path.DirectorySeparatorChar}Agents{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(s => FileAccess().IsMatch(s.Code))
            .Select(s => s.File)
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void TheDomainIsPure()
    {
        var offenders = Sources("AgentTeam.Core", "Domain")
            .Where(s => s.Code.Contains("async ", StringComparison.Ordinal) || s.Code.Contains("using AgentTeam.Core.Ports", StringComparison.Ordinal))
            .Select(s => s.File)
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void ArrowsGoOneWayInsideTheCore()
    {
        Assert.Empty(Sources("AgentTeam.Core", "Agents").Where(s => s.Code.Contains("AgentTeam.Core.Workflow", StringComparison.Ordinal) || s.Code.Contains("AgentTeam.Core.Api", StringComparison.Ordinal)).Select(s => s.File));
        Assert.Empty(Sources("AgentTeam.Core", "Workflow").Where(s => s.Code.Contains("AgentTeam.Core.Api", StringComparison.Ordinal)).Select(s => s.File));
        Assert.Empty(Sources("AgentTeam.Core", "Ports").Where(s => s.Code.Contains("AgentTeam.Core.Agents", StringComparison.Ordinal) || s.Code.Contains("AgentTeam.Core.Workflow", StringComparison.Ordinal)).Select(s => s.File));
    }

    [Fact]
    public void OnlyCompositionNamesAdapterClasses()
    {
        var offenders = Sources("AgentTeam.Cli")
            .Where(s => !s.File.EndsWith("Composition.cs", StringComparison.Ordinal))
            .Where(s => s.Code.Contains("AgentTeam.Adapters", StringComparison.Ordinal) || AdapterClass().IsMatch(s.Code))
            .Select(s => s.File)
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void AdaptersNeverUseEachOther()
    {
        foreach (var (file, code) in Sources("AgentTeam.Adapters"))
        {
            var own = file.Split(Path.DirectorySeparatorChar)[1];
            var used = AdapterNamespace().Matches(code).Select(m => m.Groups[1].Value).Where(n => n != "Shared" && n.Replace(".", "", StringComparison.Ordinal) != own.Replace(".", "", StringComparison.Ordinal));
            Assert.True(!used.Any(), $"{file} uses {string.Join(", ", used)}");
        }
    }

    [GeneratedRegex(@"//[^\n]*")] private static partial Regex LineComment();
    [GeneratedRegex(@"\bConsole\.|System\.Console|\bProcess\.|System\.Diagnostics\.Process|new Process\b|ProcessStartInfo")] private static partial Regex ConsoleOrProcess();
    [GeneratedRegex(@"\b(File|Directory|Path|FileInfo|DirectoryInfo|FileStream|StreamReader|StreamWriter)\.|using System\.IO;")] private static partial Regex FileAccess();
    [GeneratedRegex(@"\b(JsonFileBoard|FileRunStore|HerdrRuntime|HerdrOptions|GitSourceControl|GitHubCli|BashShell|ConfigSh)\b")] private static partial Regex AdapterClass();
    [GeneratedRegex(@"AgentTeam\.Adapters\.([A-Za-z]+(?:\.[A-Za-z]+)?)")] private static partial Regex AdapterNamespace();
}
