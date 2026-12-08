using AgentTeam.Core;
using AgentTeam.Core.Api;
using AgentTeam.Core.Domain;

namespace AgentTeam.Cli.Commands;

/// <summary>One `team` command: parse the arguments, call <see cref="TeamApi"/>, print the result, pick the exit code.</summary>
internal interface ICommand
{
    string Name { get; }

    Task<int> ExecuteAsync(TeamApi api, ConsoleOperator human, IReadOnlyList<string> arguments, CancellationToken ct);
}

internal static class CommandList
{
    static readonly ICommand[] All = [new BoardCommand(), new AddCommand(), new RunCommand(), new AnswerCommand(), new CleanCommand(), new DoctorCommand()];

    public static ICommand? Find(string name) => All.FirstOrDefault(c => c.Name == name || (name == "status" && c.Name == "board"));
}

internal static class Help
{
    public static int Print()
    {
        Console.WriteLine("""
            team board                      show the board
            team add "title" ["desc"]       add a task
            team run [ID] [--yes]           run the next todo task (or task ID) through the whole pipeline
            team run --all [--yes]          run every todo task, one after another (independent tasks only)
            team run ... --skip-baseline    don't run TEST_CMD on the base branch first
            team answer ID [JOB] "text"     answer the planner's questions or a blocked job, then: team run ID
            team clean ID [--reset]         close its herdr workspace and remove its worktrees
            team doctor                     one-minute check against your real herdr, git and agents
            """);
        return ExitCodes.Success;
    }
}

/// <summary>`team board`: one line per task, one indented line per subtask.</summary>
internal sealed class BoardCommand : ICommand
{
    public string Name => "board";

    public async Task<int> ExecuteAsync(TeamApi api, ConsoleOperator human, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var tasks = await api.BoardAsync(ct);
        if (tasks.Count == 0) Console.WriteLine("no tasks yet — add one with: team add \"title\"");
        foreach (var task in tasks)
        {
            var pr = task.PullRequest is null ? "" : "  → " + task.PullRequest;
            Console.WriteLine($"{Pad(task.Id, 6)} {Pad(StateWords.Of(task.Status), 12)} {task.Title}{pr}");
            foreach (var subtask in task.Subtasks)
                Console.WriteLine($"   {Pad(subtask.Id, 4)} {Pad(StateWords.Of(subtask.Status), 10)} {subtask.Title}");
        }
        return ExitCodes.Success;
    }

    /// <summary>Pads to the width; a longer value is cut.</summary>
    static string Pad(string value, int width) => value.Length >= width ? value[..width] : value.PadRight(width);
}

/// <summary>`team add "title" ["description"]`.</summary>
internal sealed class AddCommand : ICommand
{
    public string Name => "add";

    public async Task<int> ExecuteAsync(TeamApi api, ConsoleOperator human, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        if (arguments.Count < 1) throw new TeamException("usage: team add \"title\" [\"description\"]");
        var task = await api.AddAsync(arguments[0], arguments.Count > 1 ? arguments[1] : null, ct);
        Console.WriteLine($"added {task.Id} — edit .team/tasks.json to add acceptance criteria");
        return ExitCodes.Success;
    }
}

/// <summary>`team run [ID] [--yes|-y] [--all] [--skip-baseline]`, options in any order.</summary>
internal sealed class RunCommand : ICommand
{
    public string Name => "run";

    public async Task<int> ExecuteAsync(TeamApi api, ConsoleOperator human, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var result = await api.RunAsync(Parse(arguments), ct);
        return result.AnyBlockedOrFailed ? ExitCodes.Failure : ExitCodes.Success;
    }

    internal static RunRequest Parse(IReadOnlyList<string> arguments)
    {
        var request = new RunRequest();
        foreach (var argument in arguments)
        {
            request = argument switch
            {
                "--all" => request with { All = true },
                "--yes" or "-y" => request with { Approved = true },
                "--skip-baseline" => request with { SkipBaseline = true },
                _ when argument.StartsWith('-') => throw new TeamException($"unknown option {argument}"),
                _ => request with { TaskId = argument },
            };
        }
        return request;
    }
}

/// <summary>`team answer ID [JOB] "text"`: the last argument is the text, a middle one the job.</summary>
internal sealed class AnswerCommand : ICommand
{
    public string Name => "answer";

    public async Task<int> ExecuteAsync(TeamApi api, ConsoleOperator human, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        if (arguments.Count is not (2 or 3) || arguments[^1].Trim().Length == 0)
            throw new TeamException("usage: team answer ID [JOB] \"text\"");
        var result = await api.AnswerAsync(arguments[0], arguments.Count == 3 ? arguments[1] : null, arguments[^1], ct);
        Console.WriteLine(result.Message);
        return ExitCodes.Success;
    }
}

/// <summary>`team clean ID [--reset]`.</summary>
internal sealed class CleanCommand : ICommand
{
    public string Name => "clean";

    public async Task<int> ExecuteAsync(TeamApi api, ConsoleOperator human, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        if (arguments.Count is < 1 or > 2 || (arguments.Count == 2 && arguments[1] != "--reset") || arguments[0].StartsWith('-'))
            throw new TeamException("usage: team clean ID [--reset]");
        var result = await api.CleanAsync(arguments[0], arguments.Count == 2, ct);
        foreach (var message in result.Messages) Console.WriteLine(message);
        return ExitCodes.Success;
    }
}

/// <summary>`team doctor`: the check lines are printed as they happen; this prints the verdict.</summary>
internal sealed class DoctorCommand : ICommand
{
    public string Name => "doctor";

    public async Task<int> ExecuteAsync(TeamApi api, ConsoleOperator human, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var report = await api.DoctorAsync(ct);
        if (report.AllGood)
        {
            Console.WriteLine("doctor: all good");
            return ExitCodes.Success;
        }
        Console.WriteLine($"doctor: problems found — details in {report.RunLog} and {report.Logs}");
        return ExitCodes.Failure;
    }
}
