using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AgentTeam.Adapters.Shared;

/// <param name="ExitCode">127 when the program could not start; -1 when it was stopped at its time limit.</param>
internal sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut = false)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;

    public IReadOnlyList<string> OutputLines => Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Everything the program printed, for run.log.</summary>
    public string Detail => string.Join("\n", new[] { Output.Trim(), Error.Trim() }.Where(t => t.Length > 0));
}

/// <summary>
/// Runs a program the same way for every CLI-based adapter (git, gh, herdr, bash): arguments as a list (no shell
/// quoting), stdin closed, stdout and stderr captured, an optional time limit, and on the limit or on Ctrl+C the
/// whole process tree is killed. A helper shared by adapters, not an adapter.
/// </summary>
internal static class ProcessRunner
{
    /// <summary>How long to wait for output after the program ended (a detached child may keep the pipes open).</summary>
    static readonly TimeSpan Drain = TimeSpan.FromSeconds(2);

    public static async Task<ProcessResult> RunAsync(
        string program, IEnumerable<string> arguments, string? directory = null, TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string>? environment = null, bool cleanEnvironment = false, CancellationToken ct = default)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (directory is not null) start.WorkingDirectory = directory;
        if (cleanEnvironment) start.Environment.Clear();
        foreach (var (key, value) in environment ?? new Dictionary<string, string>()) start.Environment[key] = value;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            return new ProcessResult(127, "", $"{program}: {e.Message}");   // the shell's "command not found"
        }
        process.StandardInput.Close();

        var output = new StringBuilder();
        var error = new StringBuilder();
        using var stopReading = new CancellationTokenSource();
        var pumps = Task.WhenAll(PumpAsync(process.StandardOutput, output, stopReading.Token), PumpAsync(process.StandardError, error, stopReading.Token));

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout is { } t) limit.CancelAfter(t);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            if (ct.IsCancellationRequested)
            {
                await stopReading.CancelAsync();
                throw;
            }
            timedOut = true;
        }

        await Task.WhenAny(pumps, Task.Delay(Drain, CancellationToken.None));
        await stopReading.CancelAsync();
        return new ProcessResult(timedOut ? -1 : SafeExitCode(process), Snapshot(output), Snapshot(error), timedOut);
    }

    /// <summary>True when the program is on the PATH.</summary>
    public static bool IsInstalled(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(directory => File.Exists(Path.Combine(directory, program)));

    static async Task PumpAsync(StreamReader reader, StringBuilder into, CancellationToken ct)
    {
        var buffer = new char[8192];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
                lock (into) into.Append(buffer, 0, read);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or IOException)
        {
            // stopped reading: the program is gone, or a detached child keeps the pipe open
        }
    }

    static string Snapshot(StringBuilder text)
    {
        lock (text) return text.ToString();
    }

    static int SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // already gone
        }
    }
}
