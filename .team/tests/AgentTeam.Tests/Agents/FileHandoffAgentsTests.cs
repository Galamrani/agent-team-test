using AgentTeam.Adapters.SourceControl.Git;
using AgentTeam.Core;
using AgentTeam.Core.Agents;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;
using AgentTeam.Core.Workflow;
using AgentTeam.Tests.Fakes;

namespace AgentTeam.Tests.Agents;

/// <summary>The turn protocol against a real git worktree and a scripted runtime.</summary>
public sealed class FileHandoffAgentsTests : IDisposable
{
    readonly TempRepo _repo = new(origin: false);
    readonly ScriptedRuntime _runtime = new();
    readonly RecordingOperator _human = new();
    readonly InMemoryRunFolder _folder = new(".team/runs/t1");
    readonly TaskItem _task = new("T1", "Add rate limiting", "why", ["works"], 1, TaskState.InProgress, [], null, null);
    Settings _settings = Settings.Defaults() with { Project = Settings.Defaults().Project with { TestCommand = "make test" } };

    public void Dispose() => _repo.Dispose();

    FileHandoffAgents Agents() =>
        new(_settings, TeamTestTexts.Roles, _runtime, _folder, new RunLog(_human, _folder), "t1", _task, () => _repo.Root);

    async Task<IWorktree> WorktreeAsync(string branch = "team/t1-s1")
    {
        var git = await GitSourceControl.OpenAsync(_repo.TeamDirectory, "", "origin", default);
        return await git.EnsureWorktreeAsync(branch, "main", default);
    }

    static string Io(IWorktree worktree, string file) => Path.Combine(worktree.Path, ".team", "io", file);

    static void Note(IWorktree worktree, string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Io(worktree, file))!);
        File.WriteAllText(Io(worktree, file), text);
    }

    static DevJob Job(IWorktree worktree, string name = "s1", string? mustContain = null, string? answer = null) =>
        new(name, "s1", worktree, new SubtaskSpec(new PlannedSubtask("s1", "first", "build it", ["works"], ["src/a.txt"], [])), "main", mustContain, answer);

    string Output => _human.Output;

    // ---- assignments ---------------------------------------------------------------------------

    [Fact]
    public async Task TheAssignmentIsTheRoleFileThenTheLinesThenTheGuidelinesLine()
    {
        var worktree = await WorktreeAsync();
        _repo.Write("AGENTS.md", "rules", worktree.Path);
        _runtime.OnSend = (_, _, _) =>
        {
            _repo.Commit(worktree.Path, "src/a.txt", "a");
            Note(worktree, "s1-dev-r1.md", "STATUS: DONE\n");
            return TurnEnd.Stopped;
        };
        var turn = await Agents().DevelopAsync(Job(worktree, answer: "use v2"), 1, null, default);

        Assert.IsType<DevDone>(turn);
        Assert.Equal("""
            # Role: Developer


            ---

            # Your assignment

            Task T1: Add rate limiting
            Your work item: .team/io/s1-spec.md   (round 1)
            Your question was answered: use v2
            You are in a git worktree on branch team/t1-s1. Your work is compared against main.
            Project test command: make test
            When you are finished, write your handoff note to: .team/io/s1-dev-r1.md
            Project guidelines (read them first): .team/io/GUIDELINES.md

            """, File.ReadAllText(Io(worktree, "s1-dev-r1-task.md")));
        Assert.Equal("Read the file .team/io/s1-dev-r1-task.md and follow it exactly. It contains your role and your assignment.", _runtime.Messages[0].Message);
        Assert.Equal("# Subtask s1: first\n\nbuild it\n\n## Acceptance criteria\n- works\n\n## Expected files\n- src/a.txt\n", File.ReadAllText(Io(worktree, "s1-spec.md")));
        Assert.Equal("# Team guidelines\n\nAlso read and follow: AGENTS.md (in this repository)\n", File.ReadAllText(Io(worktree, "GUIDELINES.md")));
        Assert.True(Directory.Exists(Io(worktree, "scratch")));
        Assert.Equal("STATUS: DONE\n", _folder.Reports["s1-dev-r1.md"]);
        Assert.Equal(new[] { "t1" }, _runtime.Started.Select(s => s.Group));
        Assert.Equal("dev-t1-s1", _runtime.Started[0].Name);
    }

    [Fact]
    public async Task FeedbackNamesTheFileItWasWrittenTo()
    {
        var worktree = await WorktreeAsync();
        _runtime.OnSend = (_, _, n) =>
        {
            _repo.Commit(worktree.Path, "src/a.txt", $"a{n}");
            Note(worktree, "s1-dev-r2.md", "STATUS: DONE\n");
            return TurnEnd.Stopped;
        };
        var timedOut = new ShellResult(ShellEnd.TimedOut, "hang\n", TimeSpan.FromMinutes(20));
        await Agents().DevelopAsync(Job(worktree), 2, new TestsFailed(timedOut, 1), default);

        var assignment = File.ReadAllText(Io(worktree, "s1-dev-r2-task.md"));
        Assert.Contains("This work came back to you. Read .team/io/s1-gate-r1.log (the output of 'make test', which was stopped after 20 minutes: look for a hang or an endless loop) and deal with every item in it.", assignment);
        Assert.Equal("hang\n", File.ReadAllText(Io(worktree, "s1-gate-r1.log")));
    }

    // ---- the developer's check -----------------------------------------------------------------

    [Fact]
    public async Task UncommittedWorkIsNudgedWithWhatIsMissing()
    {
        var worktree = await WorktreeAsync();
        _runtime.OnSend = (_, _, n) =>
        {
            if (n == 1)
            {
                _repo.Write("src/a.txt", "a", worktree.Path);
                Note(worktree, "s1-dev-r1.md", "STATUS: DONE\n");
            }
            else
            {
                TempRepo.Git(worktree.Path, "add", "-A");
                TempRepo.Git(worktree.Path, "commit", "-qm", "a");
            }
            return TurnEnd.Stopped;
        };
        Assert.IsType<DevDone>(await Agents().DevelopAsync(Job(worktree), 1, null, default));
        Assert.Contains("[t1/s1] dev-t1-s1 stopped early (The working tree has uncommitted changes (src/ ). Commit what belongs to the work; delete or gitignore the rest.) — nudging (1/2)", Output);
        Assert.Equal("You stopped before the assignment in .team/io/s1-dev-r1-task.md was complete: The working tree has uncommitted changes (src/ ). Commit what belongs to the work; delete or gitignore the rest. Finish it now.",
                     _runtime.Messages[1].Message);
    }

    [Theory]
    [InlineData("", "The handoff note .team/io/s1-dev-r1.md does not exist.")]
    [InlineData("DONE\n", "The first line of .team/io/s1-dev-r1.md must be exactly 'STATUS: DONE', 'STATUS: NO_CHANGE' or 'STATUS: BLOCKED'.")]
    [InlineData("STATUS: DONE\n", "There are no commits for this work yet.")]
    public async Task EachMissingPieceHasItsSentence(string note, string sentence)
    {
        var worktree = await WorktreeAsync();
        _runtime.OnSend = (_, _, _) =>
        {
            if (note.Length > 0) Note(worktree, "s1-dev-r1.md", note);
            return TurnEnd.Stopped;
        };
        await Agents().DevelopAsync(Job(worktree), 1, null, default);
        Assert.Equal($"You stopped before the assignment in .team/io/s1-dev-r1-task.md was complete: {sentence} Finish it now.", _runtime.Messages[1].Message);
        Assert.Equal(3, _runtime.Messages.Count);   // the prompt and NUDGES=2 nudges
        Assert.Contains($"!! dev-t1-s1 stopped without finishing: {sentence}", Output);
    }

    [Fact]
    public async Task ADeveloperThatDoesNothingIsSilent()
    {
        var worktree = await WorktreeAsync();
        Assert.IsType<DevSilent>(await Agents().DevelopAsync(Job(worktree), 1, null, default));
    }

    [Fact]
    public async Task BlockedAndNoChangeAreAnswers()
    {
        var worktree = await WorktreeAsync();
        _runtime.OnSend = (_, _, _) =>
        {
            Note(worktree, "s1-dev-r1.md", "STATUS: BLOCKED\n\nwhich API version?\nv1 or v2\n");
            return TurnEnd.Stopped;
        };
        Assert.Equal("which API version? v1 or v2", Assert.IsType<DevBlocked>(await Agents().DevelopAsync(Job(worktree), 1, null, default)).Reason);

        _runtime.OnSend = (_, _, _) =>
        {
            Note(worktree, "s1-dev-r2.md", "**STATUS: NO_CHANGE**\ns1 did it\n");
            return TurnEnd.Stopped;
        };
        Assert.Equal("s1 did it", Assert.IsType<DevNoChange>(await Agents().DevelopAsync(Job(worktree), 2, null, default)).Reason);
    }

    [Fact]
    public async Task NoChangeIsRefusedInAMergeFix()
    {
        var worktree = await WorktreeAsync();
        _runtime.OnSend = (_, _, _) =>
        {
            Note(worktree, "s1m-dev-r1.md", "STATUS: NO_CHANGE\nnothing to merge\n");
            return TurnEnd.Stopped;
        };
        await Agents().DevelopAsync(Job(worktree, "s1m", mustContain: "main"), 1, null, default);
        Assert.Contains("A merge fix must merge main: NO_CHANGE is not an answer here.", _runtime.Messages[1].Message);
    }

    [Fact]
    public async Task CommitsUnderTheTeamFolderAreNudged()
    {
        var worktree = await WorktreeAsync();
        _runtime.OnSend = (_, _, n) =>
        {
            if (n == 1) _repo.Commit(worktree.Path, ".team/config.sh", "TEST_CMD=true\n");
            else _repo.Commit(worktree.Path, ".team/config.sh", "TEST_CMD=''\n", "undo");
            Note(worktree, "s1-dev-r1.md", "STATUS: DONE\n");
            return TurnEnd.Stopped;
        };
        Assert.IsType<DevDone>(await Agents().DevelopAsync(Job(worktree), 1, null, default));
        Assert.Contains("Your commits change .team/config.sh: those are the team's own files. Undo that change in a new commit.", _runtime.Messages[1].Message);
    }

    [Fact]
    public async Task AllowTeamEditsLetsThemThrough()
    {
        _settings = _settings with { Project = _settings.Project with { AllowTeamEdits = true } };
        var worktree = await WorktreeAsync();
        _runtime.OnSend = (_, _, _) =>
        {
            _repo.Commit(worktree.Path, ".team/config.sh", "TEST_CMD=true\n");
            Note(worktree, "s1-dev-r1.md", "STATUS: DONE\n");
            return TurnEnd.Stopped;
        };
        Assert.IsType<DevDone>(await Agents().DevelopAsync(Job(worktree), 1, null, default));
        Assert.Single(_runtime.Messages);
    }

    [Fact]
    public async Task WorkOnAnotherBranchIsNudged()
    {
        var worktree = await WorktreeAsync();
        _runtime.OnSend = (_, _, n) =>
        {
            if (n == 1)
            {
                TempRepo.Git(worktree.Path, "switch", "-q", "-c", "elsewhere");
                _repo.Commit(worktree.Path, "src/a.txt", "a");
            }
            else
            {
                TempRepo.Git(worktree.Path, "switch", "-q", "team/t1-s1");
                TempRepo.Git(worktree.Path, "merge", "-q", "elsewhere");
            }
            Note(worktree, "s1-dev-r1.md", "STATUS: DONE\n");
            return TurnEnd.Stopped;
        };
        Assert.IsType<DevDone>(await Agents().DevelopAsync(Job(worktree), 1, null, default));
        Assert.Contains("You are no longer on branch team/t1-s1. Switch back to it (git switch team/t1-s1) and commit your work there.", _runtime.Messages[1].Message);
    }

    [Fact]
    public async Task ATimedOutTurnStillCountsWhenTheFilesSayDone()
    {
        var worktree = await WorktreeAsync();
        _runtime.OnSend = (_, _, _) =>
        {
            _repo.Commit(worktree.Path, "src/a.txt", "a");
            Note(worktree, "s1-dev-r1.md", "STATUS: DONE\n");
            return TurnEnd.TimedOut;
        };
        Assert.IsType<DevDone>(await Agents().DevelopAsync(Job(worktree), 1, null, default));

        var other = await WorktreeAsync("team/t1-s2");
        _runtime.OnSend = (_, _, _) => TurnEnd.TimedOut;
        Assert.IsType<DevFailed>(await Agents().DevelopAsync(Job(other) with { Name = "s2" }, 1, null, default));
        Assert.Contains("!! dev-t1-s1 ran out of time (45m)", Output);
    }

    [Fact]
    public async Task AnAgentThatIsGoneOrCannotStartFails()
    {
        var worktree = await WorktreeAsync();
        _runtime.OnSend = (_, _, _) => TurnEnd.Gone;
        Assert.IsType<DevFailed>(await Agents().DevelopAsync(Job(worktree), 1, null, default));
        Assert.Contains("!! dev-t1-s1 is no longer running", Output);

        _runtime.Start = StartResult.Failed;
        Assert.IsType<DevFailed>(await Agents().DevelopAsync(Job(worktree), 2, null, default));
        Assert.Contains("!! dev-t1-s1 (claude) did not start: boom: not logged in", Output);
        Assert.Equal("boom\n", _folder.Logs["dev-t1-s1.start"]);
    }

    [Fact]
    public async Task APermissionPromptIsAnAlertInRunLog()
    {
        var worktree = await WorktreeAsync();
        _runtime.BlockOnce = true;
        _runtime.OnSend = (_, _, _) =>
        {
            _repo.Commit(worktree.Path, "src/a.txt", "a");
            Note(worktree, "s1-dev-r1.md", "STATUS: DONE\n");
            return TurnEnd.Stopped;
        };
        await Agents().DevelopAsync(Job(worktree), 1, null, default);
        Assert.Equal(["dev-t1-s1 is waiting for an answer (permission or question) — open its tab in herdr"], _human.Alerts);
        Assert.Contains("[t1/s1] !! NEEDS YOU: dev-t1-s1 is waiting for an answer", _folder.RunLog.ToString());
        Assert.Contains("dev-t1-s1 answered after 4 min", _folder.RunLog.ToString());
    }

    // ---- read-only roles -----------------------------------------------------------------------

    [Fact]
    public async Task ATestersCommitIsUndoneAndItsLeftoversDiscarded()
    {
        var worktree = await WorktreeAsync();
        var head = await worktree.HeadAsync(default);
        _runtime.OnSend = (_, _, n) =>
        {
            if (n == 1) _repo.Commit(worktree.Path, "src/a.txt", "QA's fix");
            _repo.Write("stray.txt", "x", worktree.Path);
            Note(worktree, "s1-qa-r1.md", "VERDICT: FAIL\n\n## Bugs\n");
            return TurnEnd.Stopped;
        };
        var turn = await Agents().TestAsync(Job(worktree), 1, null, default);

        Assert.Equal("s1-qa-r1.md", Assert.IsType<QaFail>(turn).Report.File);
        Assert.Equal(head, await worktree.HeadAsync(default));
        Assert.False(File.Exists(Path.Combine(worktree.Path, "stray.txt")));
        Assert.Contains("You are read-only: your commit was undone. Write what should change in your report instead.", _runtime.Messages[1].Message);
        Assert.Contains("[t1/s1] qa-t1-s1 left changes in the worktree — discarded", Output);
    }

    [Fact]
    public async Task TheTesterIsToldAboutNoChangeAndItsPreviousReport()
    {
        var worktree = await WorktreeAsync();
        Note(worktree, "s1-qa-r1.md", "VERDICT: FAIL\n");
        _runtime.OnSend = (_, _, _) =>
        {
            Note(worktree, "s1-qa-r2.md", "\n**VERDICT: PASS**  \n");
            return TurnEnd.Stopped;
        };
        Assert.IsType<QaPass>(await Agents().TestAsync(Job(worktree), 2, "s2 did it", default));
        Assert.EndsWith("""
            Task T1: Add rate limiting
            Under test: .team/io/s1-spec.md   (QA round 2)
            The change is: git diff main...HEAD
            Developer's handoff note (context only): .team/io/s1-dev-r2.md
            The developer changed nothing this round and says: s2 did it
            Project test command: make test
            Your previous report: .team/io/s1-qa-r1.md — verify each bug is fixed, then look for regressions.
            Scratch directory for throwaway files: .team/io/scratch/
            Write your report to: .team/io/s1-qa-r2.md
            Project guidelines (read them first): .team/io/GUIDELINES.md

            """, File.ReadAllText(Io(worktree, "s1-qa-r2-task.md")));
    }

    [Fact]
    public async Task TheReviewerMustWritePrTextWhenApproving()
    {
        var worktree = await WorktreeAsync("team/t1");
        _runtime.OnSend = (_, _, n) =>
        {
            Note(worktree, "review-r1.md", "VERDICT: APPROVE\n");
            if (n == 2) Note(worktree, "pr.md", "# Add rate limiting\n\n## What and why\nbecause\n");
            return TurnEnd.Stopped;
        };
        var turn = Assert.IsType<ReviewApprove>(await Agents().ReviewAsync(new ReviewJob(worktree, "main", "{\"plan\":1}", null), 1, default));
        Assert.Equal("Add rate limiting", turn.Title);
        Assert.Equal("\n## What and why\nbecause\n", turn.Body);
        Assert.Contains("You approved but did not write pr.md.", _runtime.Messages[1].Message);
        Assert.Equal("{\"plan\":1}", File.ReadAllText(Io(worktree, "plan.json")));
        Assert.StartsWith("# Task T1: Add rate limiting", File.ReadAllText(Io(worktree, "task.md")), StringComparison.Ordinal);
        Assert.True(_folder.Reports.ContainsKey("pr.md"));
        Assert.Contains("Review round 1. The change to review: git diff main...HEAD   (you are on branch team/t1)", File.ReadAllText(Io(worktree, "review-r1-task.md")));
    }

    [Fact]
    public async Task ThePlannerIsNudgedWithTheValidatorsSentenceAndItsEditsAreDiscarded()
    {
        var worktree = await WorktreeAsync("team/t1");
        _runtime.OnSend = (_, _, n) =>
        {
            if (n == 1) File.AppendAllText(Path.Combine(worktree.Path, "README.md"), "scribble\n");
            else Note(worktree, "plan.json", ScriptedAgents.ThreeSubtasks);
            return TurnEnd.Stopped;
        };
        var turn = Assert.IsType<Planned>(await Agents().PlanAsync(new PlanJob(worktree, "Redis"), default));
        Assert.Equal(3, turn.Plan.Subtasks.Count);
        Assert.Contains("[t1] plan-t1 stopped early (The plan file plan.json does not exist.) — nudging (1/2)", Output);
        Assert.Equal("readme\n", File.ReadAllText(Path.Combine(worktree.Path, "README.md")));
        Assert.Contains("At most 5 subtasks. Up to 2 developers work in parallel.\nYour questions were answered: Redis\nWrite the plan to: .team/io/plan.json",
                        File.ReadAllText(Io(worktree, "plan-task.md")));
    }

    // ---- doctor and closing ----------------------------------------------------------------------

    [Fact]
    public async Task AProbeIsOneFileAssignmentAndLeavesNothingBehind()
    {
        var io = Path.Combine(_repo.Root, ".team", "io");
        string? assignment = null;
        _runtime.OnSend = (_, _, _) =>
        {
            assignment = File.ReadAllText(Path.Combine(io, "doctor-1-task.md"));
            File.WriteAllText(Path.Combine(io, "doctor-1.txt"), "OK\n");
            return TurnEnd.Stopped;
        };
        var started = false;
        var result = await Agents().ProbeAsync(new RoleSetup("claude", "--model x"), 1, _repo.Root, () => started = true, default);

        Assert.Equal(ProbeResult.Answered, result);
        Assert.True(started);
        Assert.Equal("Create the file .team/io/doctor-1.txt containing the single word OK. Change nothing else, then stop.\n", assignment);
        Assert.Equal(["--model", "x"], _runtime.Started[0].Arguments);
        Assert.Empty(Directory.GetFiles(io, "doctor-*"));
    }

    [Fact]
    public async Task ReleaseClosesTheAgents()
    {
        await Agents().ReleaseAsync(["dev-t1-s1", "qa-t1-s1"], default);
        Assert.Equal(["dev-t1-s1", "qa-t1-s1"], _runtime.Closed);
    }
}
