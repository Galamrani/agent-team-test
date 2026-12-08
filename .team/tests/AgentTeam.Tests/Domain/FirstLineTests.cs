using AgentTeam.Core.Domain;

namespace AgentTeam.Tests.Domain;

public class FirstLineTests
{
    [Theory]
    [InlineData("VERDICT: PASS\n", "VERDICT: PASS")]
    [InlineData("\n\n**VERDICT: PASS**  \n", "VERDICT: PASS")]
    [InlineData("# STATUS: DONE\nmore", "STATUS: DONE")]
    [InlineData("> * STATUS: BLOCKED\r\n", "STATUS: BLOCKED")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void TheFirstNonBlankLineWithoutDecoration(string? text, string line) => Assert.Equal(line, FirstLine.Of(text));

    [Fact]
    public void TheLinesAfterTheStatusLine() =>
        Assert.Equal("which API version? v1 or v2", FirstLine.After("\nSTATUS: BLOCKED\n\nwhich API version?\n v1 or v2 \n"));

    [Fact]
    public void AtMostFiveLinesAfterIt() => Assert.Equal("1 2 3 4 5", FirstLine.After("STATUS: BLOCKED\n1\n2\n3\n4\n5\n6\n"));

    [Fact]
    public void TheRestIsEverythingAfterTheTitle() => Assert.Equal("\n## What and why\nbecause\n", FirstLine.Rest("\nAdd the thing\n\n## What and why\nbecause\n"));
}
