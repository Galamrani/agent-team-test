using AgentTeam.Core.Domain;

namespace AgentTeam.Tests.Domain;

public class NamesTests
{
    [Theory]
    [InlineData("T1", "t1")]
    [InlineData("PROJ-12", "proj-12")]
    [InlineData("  Hello, World!! ", "hello-world")]
    [InlineData("a__b..c", "a-b-c")]
    [InlineData("A-very-long-task-identifier-indeed", "a-very-long-task")]
    [InlineData("!!!", "")]
    public void Slugs(string id, string slug) => Assert.Equal(slug, Names.Slug(id));

    [Fact]
    public void BranchesFoldersAndAgents()
    {
        Assert.Equal("team/t1", Names.IntegrationBranch("t1"));
        Assert.Equal("team/t1-s2", Names.SubtaskBranch("t1", "s2"));
        Assert.Equal("t1-s2", Names.WorktreeFolder("team/t1-s2"));
        Assert.Equal("t1", Names.WorktreeFolder("team/t1"));
        Assert.Equal("plan-t1", Names.Planner("t1"));
        Assert.Equal("dev-t1-s1", Names.Developer("t1", "s1"));
        Assert.Equal("qa-t1-fix", Names.Tester("t1", Names.FixSuffix));
        Assert.Equal("rev-t1", Names.Reviewer("t1"));
        Assert.Equal("Merge s1: Route and handler", Names.MergeMessage("s1", "Route and handler"));
    }

    [Theory]
    [InlineData("team/api", true)]
    [InlineData("team/api-s2", true)]
    [InlineData("team/api-s17", true)]
    [InlineData("api", true)]
    [InlineData("api-s3", true)]
    [InlineData("team/api-v2", false)]
    [InlineData("team/api-v2-s1", false)]
    [InlineData("api-v2", false)]
    [InlineData("team/apiary", false)]
    [InlineData("team/api-s", false)]
    [InlineData("team/api-s2x", false)]
    [InlineData("team/api-sx", false)]
    public void ATaskOwnsExactNamesOnly(string name, bool belongs) => Assert.Equal(belongs, Names.BelongsToTask("api", name));

    [Theory]
    [InlineData("s1", "s1")]
    [InlineData("s12m", "s12")]
    [InlineData("fix0", null)]
    [InlineData("plan", null)]
    public void JobsKnowTheirSubtask(string job, string? subtask) => Assert.Equal(subtask, Names.SubtaskOfJob(job));
}
