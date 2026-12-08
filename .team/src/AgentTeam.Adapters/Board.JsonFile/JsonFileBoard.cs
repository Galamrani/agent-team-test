using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Adapters.Board.JsonFile;

/// <summary>
/// The local board: .team/tasks.json (SPEC.md §6.2). Hides the JSON format, keeps fields it doesn't know, writes
/// atomically, and holds a lock across processes (tasks.json.lock) around every read-change-write, so a run and a
/// `team add` in another pane never lose each other's changes. The id rule (T&lt;highest+1&gt;) belongs here.
/// </summary>
public sealed class JsonFileBoard(string path) : ITaskBoard, IDisposable
{
    static readonly JsonNamingPolicy Naming = JsonNamingPolicy.SnakeCaseLower;
    static readonly TimeSpan LockWait = TimeSpan.FromSeconds(30);

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = Naming,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // keep quotes and non-ASCII readable
        Converters = { new JsonStringEnumConverter(Naming, allowIntegerValues: false) },
    };

    readonly SemaphoreSlim _inProcess = new(1, 1);

    public string FilePath { get; } = path;

    public async Task<IReadOnlyList<TaskItem>> ListAsync(CancellationToken ct) => (await ReadAsync(ct)).Tasks.Select(ToItem).ToList();

    public async Task<TaskItem?> FindAsync(string taskId, CancellationToken ct) =>
        (await ReadAsync(ct)).Tasks.Where(t => t.Id == taskId).Select(ToItem).FirstOrDefault();

    public async Task<TaskItem> AddAsync(NewTask task, CancellationToken ct)
    {
        BoardTask? added = null;
        await UpdateAsync(board =>
        {
            added = new BoardTask
            {
                Id = $"T{NextNumber(board) + 1}",
                Title = task.Title,
                Description = task.Description ?? "",
                Priority = board.Tasks.Count + 1,
            };
            board.Tasks.Add(added);
        }, ct);
        return ToItem(added!);
    }

    public Task SaveProgressAsync(string taskId, TaskProgress progress, CancellationToken ct) => UpdateAsync(board =>
    {
        foreach (var task in board.Tasks.Where(t => t.Id == taskId))
        {
            task.Status = progress.Status;
            task.Branch = progress.Branch;
            task.Pr = progress.PullRequest;
            var old = task.Subtasks.ToDictionary(s => s.Id, s => s.Extra);
            task.Subtasks = progress.Subtasks.Select(s => new BoardSubtask
            {
                Id = s.Id,
                Title = s.Title,
                DependsOn = [.. s.DependsOn],
                Status = s.Status,
                Extra = old.GetValueOrDefault(s.Id),   // your own fields on a subtask are kept
            }).ToList();
        }
    }, ct);

    public void Dispose() => _inProcess.Dispose();

    static int NextNumber(BoardFile board) => board.Tasks
        .Select(t => t.Id)
        .Where(id => id.Length > 1 && id[0] == 'T' && id[1..].All(char.IsAsciiDigit))
        .Select(id => int.TryParse(id[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
        .DefaultIfEmpty(0)
        .Max();

    static TaskItem ToItem(BoardTask t) => new(
        t.Id, t.Title, t.Description, t.Acceptance ?? [], t.Priority, t.Status,
        (t.Subtasks ?? []).Select(s => new SubtaskView(s.Id, s.Title, s.DependsOn ?? [], s.Status)).ToList(),
        t.Branch, t.Pr);

    async Task<BoardFile> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(FilePath)) return new BoardFile();   // a missing file is an empty board
        try
        {
            var text = await File.ReadAllTextAsync(FilePath, ct);
            var board = text.Trim().Length == 0 ? new BoardFile() : JsonSerializer.Deserialize<BoardFile>(text, Json) ?? new BoardFile();
            board.Tasks ??= [];
            foreach (var task in board.Tasks)
            {
                task.Acceptance ??= [];
                task.Subtasks ??= [];
            }
            return board;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new TeamException($"cannot read {FilePath}: {e.Message}");
        }
    }

    /// <summary>Read, change, write atomically, all under the cross-process lock.</summary>
    async Task UpdateAsync(Action<BoardFile> change, CancellationToken ct)
    {
        await _inProcess.WaitAsync(ct);
        try
        {
            await using var _ = await LockAsync(ct);
            var board = await ReadAsync(ct);
            change(board);
            var temporary = $"{FilePath}.tmp.{Environment.ProcessId}";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(board, Json) + "\n", ct);
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            _inProcess.Release();
        }
    }

    async Task<FileStream> LockAsync(CancellationToken ct)
    {
        var lockFile = FilePath + ".lock";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(lockFile))!);
        var deadline = DateTime.UtcNow + LockWait;
        while (true)
        {
            try
            {
                return new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, ct);
            }
            catch (IOException e)
            {
                throw new TeamException($"cannot lock {lockFile}: {e.Message}");
            }
        }
    }

    // tasks.json as it is on disk. Fields this code does not know are kept as they are (JsonExtensionData).
    internal sealed class BoardFile
    {
        public List<BoardTask> Tasks { get; set; } = [];
        [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    }

    internal sealed class BoardTask
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string? Description { get; set; } = "";
        public List<string> Acceptance { get; set; } = [];
        public int? Priority { get; set; }
        public TaskState Status { get; set; } = TaskState.Todo;
        public List<BoardSubtask> Subtasks { get; set; } = [];
        public string? Branch { get; set; }
        public string? Pr { get; set; }
        [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    }

    internal sealed class BoardSubtask
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public List<string> DependsOn { get; set; } = [];
        public SubtaskState Status { get; set; } = SubtaskState.Todo;
        [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    }
}
