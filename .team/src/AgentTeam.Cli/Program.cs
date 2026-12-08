// team — runs a planner / developer / QA / reviewer agent team on a task board, inside herdr.
// Started by .team/bin/team, which builds this project and sets TEAM_DIR. docs/ARCHITECTURE.md explains the parts.
using AgentTeam.Cli;
using AgentTeam.Cli.Commands;
using AgentTeam.Core;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;   // stop cleanly: running programs are killed with their children, agents keep running
    cancellation.Cancel();
};

try
{
    var name = args.Length > 0 ? args[0] : "board";
    if (name is "help" or "-h" or "--help") return Help.Print();   // works anywhere: nothing is loaded first

    var command = CommandList.Find(name) ?? throw new TeamException($"unknown command '{name}' (try: team help)");
    var teamDirectory = Environment.GetEnvironmentVariable("TEAM_DIR")
        ?? throw new TeamException("TEAM_DIR is not set; start the orchestrator with .team/bin/team");
    var (api, human) = await Composition.BuildAsync(teamDirectory, cancellation.Token);
    return await command.ExecuteAsync(api, human, args.Skip(1).ToList(), cancellation.Token);
}
catch (TeamException e)
{
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] ERROR: {e.Message}");
    return ExitCodes.Failure;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    await Console.Error.WriteLineAsync("\nteam: stopped (agents keep running in herdr; run the same command again to continue)");
    return ExitCodes.Cancelled;
}
