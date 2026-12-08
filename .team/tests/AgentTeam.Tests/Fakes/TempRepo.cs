using System.Diagnostics;

namespace AgentTeam.Tests.Fakes;

/// <summary>A throwaway git repository with a .team/ folder and (optionally) a bare origin, for tests that run real git.</summary>
public sealed class TempRepo : IDisposable
{
    static TempRepo()
    {
        foreach (var (key, value) in new[] { ("GIT_AUTHOR_NAME", "t"), ("GIT_AUTHOR_EMAIL", "t@t"), ("GIT_COMMITTER_NAME", "t"), ("GIT_COMMITTER_EMAIL", "t@t") })
            Environment.SetEnvironmentVariable(key, value);
    }

    public TempRepo(bool origin = true)
    {
        Directory = Path.Combine(Path.GetTempPath(), "agent-team-tests", Guid.NewGuid().ToString("N")[..12]);
        Root = Path.Combine(Directory, "repo");
        System.IO.Directory.CreateDirectory(Path.Combine(Root, ".team"));
        Git(Directory, "init", "-q", "-b", "main", Root);
        Root = Git(Root, "rev-parse", "--show-toplevel");   // as git prints it (/private/var on macOS)
        Write("README.md", "readme\n");
        Write("shared.txt", "base\n");
        Write(".team/config.sh", "TEST_CMD=''\n");
        Git(Root, "add", "-A");
        Git(Root, "commit", "-qm", "init");
        File.AppendAllText(Path.Combine(Root, ".git", "info", "exclude"), ".team/io/\n.team/runs/\n");   // as team run does
        if (origin)
        {
            Origin = Path.Combine(Directory, "origin.git");
            Git(Directory, "init", "-q", "--bare", "-b", "main", Origin);
            Git(Root, "remote", "add", "origin", Origin);
            Git(Root, "push", "-q", "-u", "origin", "main");
        }
    }

    public string Directory { get; }
    public string Root { get; }
    public string? Origin { get; }
    public string TeamDirectory => Path.Combine(Root, ".team");
    public string WorktreeRoot => Path.Combine(Path.GetDirectoryName(Root)!, "repo-worktrees");

    public void Write(string relative, string text, string? root = null)
    {
        var path = Path.Combine(root ?? Root, relative);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public void Commit(string root, string file, string text, string message = "change")
    {
        Write(file, text, root);
        Git(root, "add", "-A");
        Git(root, "commit", "-qm", message);
    }

    /// <summary>Runs git; throws with its output when it fails.</summary>
    public static string Git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error}");
        return output.Trim();
    }

    public static bool Succeeds(string directory, params string[] arguments)
    {
        try
        {
            Git(directory, arguments);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }
}
