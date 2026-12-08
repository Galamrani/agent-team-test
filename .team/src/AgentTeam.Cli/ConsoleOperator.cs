using System.ComponentModel;
using System.Diagnostics;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Cli;

/// <summary>
/// You, at a terminal: progress lines, the plan question ([y/N]), the bell and NOTIFY_CMD. Another frontend (a
/// web page, a herdr sidebar) would implement <see cref="IOperator"/> its own way.
/// </summary>
internal sealed class ConsoleOperator(string notifyCommand) : IOperator
{
    readonly object _gate = new();

    public void Show(LogLine line)
    {
        lock (_gate) Console.WriteLine(line.Render());
    }

    public void Warn(string message)
    {
        lock (_gate) Console.Error.WriteLine($"team: warning: {message}");
    }

    public async Task AlertAsync(string message, CancellationToken ct)
    {
        if (!Console.IsOutputRedirected)
            lock (_gate) Console.Write('\a');
        if (notifyCommand.Length == 0) return;
        try
        {
            using var notify = Process.Start(new ProcessStartInfo("bash")
            {
                ArgumentList = { "-c", notifyCommand + " \"$1\"", "notify", message },
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (notify is null) return;
            notify.StandardInput.Close();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                await notify.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                notify.Kill(entireProcessTree: true);
            }
        }
        catch (Win32Exception)
        {
            // no bash: the line and the bell still reached you
        }
    }

    public Task<bool> ConfirmPlanAsync(Plan plan, CancellationToken ct)
    {
        if (Console.IsInputRedirected) return Task.FromResult(false);   // nobody to ask: stop and let you review
        lock (_gate) Console.Write("Start the developers on this plan? [y/N] ");
        var answer = Console.ReadLine()?.Trim();
        return Task.FromResult(answer is "y" or "Y" or "yes");
    }
}
