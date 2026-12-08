using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Adapters.RunStore.Files;

/// <summary>
/// The run folders under .team/runs/ (SPEC.md §6.4). One process per task: opening a folder takes an OS file lock
/// on runs/&lt;slug&gt;/lock that the OS releases when the process ends, even in a crash; the holder's process id is
/// in lock.pid, for the message only.
/// </summary>
/// <param name="root">The runs folder.</param>
/// <param name="location">The same folder as messages name it: ".team/runs".</param>
public sealed class FileRunStore(string root, string location) : IRunStore
{
    public string Root { get; } = root;

    public Task<IRunFolder> OpenAsync(string slug, CancellationToken ct)
    {
        var directory = Path.Combine(Root, slug);
        foreach (var folder in new[] { "reports", "logs" }) Directory.CreateDirectory(Path.Combine(directory, folder));
        FileStream lockStream;
        try
        {
            lockStream = new FileStream(Path.Combine(directory, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e) when (e is not (FileNotFoundException or DirectoryNotFoundException))
        {
            throw new TaskBusyException(ReadPid(Path.Combine(directory, "lock.pid")));
        }
        File.WriteAllText(Path.Combine(directory, "lock.pid"), Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "\n");
        return Task.FromResult<IRunFolder>(new FileRunFolder(directory, $"{location}/{slug}", lockStream));
    }

    public Task DeleteAsync(string slug, CancellationToken ct)
    {
        var directory = Path.Combine(Root, slug);
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        return Task.CompletedTask;
    }

    static int? ReadPid(string file)
    {
        try
        {
            return int.TryParse(File.ReadAllText(file).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) ? pid : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

internal sealed class FileRunFolder(string directory, string location, FileStream lockStream) : IRunFolder
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
    };

    readonly object _logGate = new();

    public string Location { get; } = location;

    string StateFile => Path.Combine(directory, "state.json");
    string PlanFile => Path.Combine(directory, "plan.json");

    public async Task<RunState?> LoadStateAsync(CancellationToken ct)
    {
        if (!File.Exists(StateFile)) return null;
        string text;
        try
        {
            text = await File.ReadAllTextAsync(StateFile, ct);
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.TryGetProperty("version", out var v) && v.TryGetInt32(out var version) && version > RunState.FormatVersion)
                throw new UnknownStateVersionException(version, $"{Location}/state.json");
            return JsonSerializer.Deserialize<RunState>(text, Json);
        }
        catch (JsonException e)
        {
            throw new TeamException($"cannot read {Location}/state.json: {e.Message}");
        }
    }

    public Task SaveStateAsync(RunState state, CancellationToken ct) => WriteAtomicallyAsync(StateFile, JsonSerializer.Serialize(state, Json) + "\n", ct);

    public async Task<string?> LoadPlanAsync(CancellationToken ct) => File.Exists(PlanFile) ? await File.ReadAllTextAsync(PlanFile, ct) : null;

    public Task SavePlanAsync(string json, CancellationToken ct) => WriteAtomicallyAsync(PlanFile, json, ct);

    public async Task SetPlanAsideAsync(string json, CancellationToken ct)
    {
        await WriteAtomicallyAsync(Path.Combine(directory, "plan.blocked.json"), json, ct);
        File.Delete(PlanFile);
    }

    public Task SaveReportAsync(string name, string content, CancellationToken ct) =>
        File.WriteAllTextAsync(Path.Combine(directory, "reports", name), content, ct);

    public Task SaveLogAsync(string name, string content, CancellationToken ct) =>
        File.WriteAllTextAsync(Path.Combine(directory, "logs", name), content, ct);

    public Task KeepAttemptAsync(int attempt, CancellationToken ct)
    {
        var target = Path.Combine(directory, "attempts", attempt.ToString(CultureInfo.InvariantCulture));
        foreach (var folder in new[] { "reports", "logs" }) Copy(Path.Combine(directory, folder), Path.Combine(target, folder));
        return Task.CompletedTask;
    }

    public void AppendRunLog(string text)
    {
        lock (_logGate) File.AppendAllText(Path.Combine(directory, "run.log"), text);
    }

    public ValueTask DisposeAsync() => lockStream.DisposeAsync();

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        foreach (var sub in Directory.GetDirectories(from)) Copy(sub, Path.Combine(to, Path.GetFileName(sub)));
    }

    static async Task WriteAtomicallyAsync(string file, string content, CancellationToken ct)
    {
        var temporary = $"{file}.tmp.{Environment.ProcessId}";
        try
        {
            await File.WriteAllTextAsync(temporary, content, ct);
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new TeamException($"could not write {file}: {e.Message}");
        }
    }
}
