using AgentTeam.Core.Domain;

namespace AgentTeam.Tests.Domain;

public class PlanValidatorTests
{
    static string Plan(params string[] subtasks) => $$"""{"summary":"s","subtasks":[{{string.Join(",", subtasks)}}]}""";

    static string Sub(string id, string deps = "", string title = "t", string acceptance = "\"a\"", string description = "\"d\"") =>
        $$"""{"id":"{{id}}","title":"{{title}}","description":{{description}},"acceptance":[{{acceptance}}],"depends_on":[{{deps}}]}""";

    static string? Problem(string? json, int max = 5) => PlanValidator.Check(json, max).Problem;

    [Fact]
    public void AValidPlanIsRead()
    {
        var check = PlanValidator.Check(Plan(Sub("s1"), Sub("s2", "\"s1\"")), 5);
        Assert.True(check.IsValid);
        Assert.Equal(["s1", "s2"], check.Plan!.Subtasks.Select(s => s.Id));
        Assert.Equal(["s1"], check.Plan.Subtask("s2").DependsOn);
        Assert.Equal("s", check.Plan.Summary);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n")]
    public void AMissingOrEmptyFileIsNamed(string? json) => Assert.Equal("The plan file plan.json does not exist.", Problem(json));

    [Fact]
    public void BrokenJsonIsNamed() => Assert.Equal("The plan file is not valid JSON.", Problem("{\"subtasks\": ["));

    [Theory]
    [InlineData("""{"summary":"no subtasks"}""")]
    [InlineData("""{"subtasks":[]}""")]
    [InlineData("""{"subtasks":"s1"}""")]
    [InlineData("""[1,2]""")]
    [InlineData("""{"subtasks":[{"id":"x1","title":"t","description":"d","acceptance":["a"]}]}""")]
    [InlineData("""{"subtasks":[{"id":"s1","description":"d","acceptance":["a"]}]}""")]
    [InlineData("""{"subtasks":[{"id":"s1","title":"t","acceptance":["a"]}]}""")]
    [InlineData("""{"subtasks":[{"id":"s1","title":"t","description":"d","acceptance":[]}]}""")]
    [InlineData("""{"subtasks":[{"id":"s1","title":"t","description":"d"}]}""")]
    [InlineData("""{"subtasks":[{"id":"s1","title":42,"description":"d","acceptance":["a"]}]}""")]
    public void TheWrongShapeIsASchemaProblem(string json) => Assert.Equal(PlanValidator.Schema, Problem(json));

    [Fact]
    public void AnEmptyDescriptionIsAllowed() => Assert.Null(Problem(Plan(Sub("s1", description: "\"\""))));

    [Fact]
    public void SummaryFilesAndDependsOnAreOptional() =>
        Assert.Null(Problem("""{"subtasks":[{"id":"s1","title":"t","description":"d","acceptance":["a"]}]}"""));

    [Theory]
    [InlineData("s1", "s2")]
    [InlineData("s1", "s1\" , \"s9")]
    public void BadReferencesAreNamed(string first, string deps) =>
        Assert.Equal(PlanValidator.BadReferences, Problem(Plan(Sub(first), Sub("s2", $"\"{deps}\""))));

    [Fact]
    public void ADependencyOnItselfIsABadReference() => Assert.Equal(PlanValidator.BadReferences, Problem(Plan(Sub("s1", "\"s1\""))));

    [Fact]
    public void DuplicateIdsAreNamed() => Assert.Equal(PlanValidator.BadReferences, Problem(Plan(Sub("s1"), Sub("s1"))));

    [Fact]
    public void ACycleOfTwoIsNamedInTheNudge() =>
        Assert.Equal("Subtasks s2 and s3 depend on each other: s2 → s3 → s2. Order them, or merge them into one subtask.",
                     Problem(Plan(Sub("s1"), Sub("s2", "\"s3\""), Sub("s3", "\"s2\""))));

    [Fact]
    public void ALongerCycleListsEveryMember() =>
        Assert.Equal("Subtasks s1, s3 and s2 depend on each other: s1 → s3 → s2 → s1. Order them, or merge them into one subtask.",
                     Problem(Plan(Sub("s1", "\"s3\""), Sub("s2", "\"s1\""), Sub("s3", "\"s2\""))));

    [Fact]
    public void TooManySubtasksAreNamed() =>
        Assert.Equal("The plan has 3 subtasks; the limit is 2.", Problem(Plan(Sub("s1"), Sub("s2"), Sub("s3")), max: 2));

    [Fact]
    public void ParsingIsLenient() =>
        Assert.Null(Problem("""{"Summary":"x","Subtasks":[{"ID":"s1","Title":"t","Description":"d","Acceptance":["a"],"DependsOn":[]}]}"""));

    [Fact]
    public void ABlockedSubtaskIsTheQuestion()
    {
        var plan = PlanValidator.Check(Plan(Sub("s1", title: "BLOCKED: which database?")), 5).Plan!;
        Assert.Equal("s1", plan.Question?.Id);
        Assert.Null(PlanValidator.Check(Plan(Sub("s1")), 5).Plan!.Question);
    }

    [Fact]
    public void TheOutlineShowsDependencies() =>
        Assert.Equal(["   s1  t", "   s2  t   (after s1)"], PlanValidator.Check(Plan(Sub("s1"), Sub("s2", "\"s1\"")), 5).Plan!.Outline());
}
