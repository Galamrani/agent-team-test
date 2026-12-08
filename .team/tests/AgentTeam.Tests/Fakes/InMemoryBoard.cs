using AgentTeam.Core.Domain;
using AgentTeam.Core.Ports;

namespace AgentTeam.Tests.Fakes;

/// <summary>A board in memory. Behaves like <c>JsonFileBoard</c> (the board contract tests prove it).</summary>
public sealed class InMemoryBoard : ITaskBoard
{
    readonly List<TaskItem> _tasks = [];
    readonly object _gate = new();

    /// <summary>The next writes that fail (a remote board timing out).</summary>
    public int FailingWrites { get; set; }

    public int Writes { get; private set; }

    public Task<IReadOnlyList<TaskItem>> ListAsync(CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<TaskItem>>(_tasks.ToList());
    }

    public Task<TaskItem?> FindAsync(string taskId, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_tasks.FirstOrDefault(t => t.Id == taskId));
    }

    public Task<TaskItem> AddAsync(NewTask task, CancellationToken ct)
    {
        lock (_gate)
        {
            var highest = _tasks.Select(t => t.Id)
                .Where(id => id.Length > 1 && id[0] == 'T' && id[1..].All(char.IsAsciiDigit))
                .Select(id => int.Parse(id[1..], System.Globalization.CultureInfo.InvariantCulture))
                .DefaultIfEmpty(0).Max();
            var item = new TaskItem($"T{highest + 1}", task.Title, task.Description ?? "", [], _tasks.Count + 1, TaskState.Todo, [], null, null);
            _tasks.Add(item);
            return Task.FromResult(item);
        }
    }

    public Task SaveProgressAsync(string taskId, TaskProgress progress, CancellationToken ct)
    {
        lock (_gate)
        {
            if (FailingWrites > 0)
            {
                FailingWrites--;
                throw new IOException("the board is not answering");
            }
            Writes++;
            var i = _tasks.FindIndex(t => t.Id == taskId);
            if (i >= 0)
                _tasks[i] = _tasks[i] with { Status = progress.Status, Branch = progress.Branch, PullRequest = progress.PullRequest, Subtasks = progress.Subtasks };
            return Task.CompletedTask;
        }
    }

    public InMemoryBoard With(string id, string title = "a task", TaskState status = TaskState.Todo, int? priority = null)
    {
        lock (_gate) _tasks.Add(new TaskItem(id, title, "why", ["it works"], priority, status, [], null, null));
        return this;
    }

    public TaskItem Get(string id)
    {
        lock (_gate) return _tasks.First(t => t.Id == id);
    }

    public void Set(string id, TaskState status)
    {
        lock (_gate)
        {
            var i = _tasks.FindIndex(t => t.Id == id);
            _tasks[i] = _tasks[i] with { Status = status };
        }
    }
}
