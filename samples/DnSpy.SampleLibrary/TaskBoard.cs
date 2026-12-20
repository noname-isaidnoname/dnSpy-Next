namespace DnSpy.SampleLibrary;

/// <summary>Small service that exercises iterators, async streams, pattern matching and closures.</summary>
public sealed class TaskBoard
{
    private readonly ITaskRepository _repository;
    private readonly List<Action<string>> _listeners = new();

    public TaskBoard(ITaskRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public void Subscribe(Action<string> listener) => _listeners.Add(listener);

    public async Task<int> ImportAsync(IEnumerable<(string Title, Priority Priority)> rows, CancellationToken ct = default)
    {
        var count = 0;
        foreach (var (title, priority) in rows)
        {
            ct.ThrowIfCancellationRequested();
            var item = new WorkItem(0, title.Trim(), priority)
            {
                CreatedAt = DateTime.UtcNow,
                Tags = { "imported", priority.ToString().ToLowerInvariant() },
            };
            await _repository.AddAsync(item, ct).ConfigureAwait(false);
            count++;
            Notify($"Imported #{item.Id}: {item.Title}");
        }
        return count;
    }

    public async Task<string> BuildReportAsync(DateTime now, CancellationToken ct = default)
    {
        var items = await _repository.GetAllAsync(ct).ConfigureAwait(false);
        var overdue = new List<WorkItem>();
        await foreach (var item in StreamAsync(now, ct).ConfigureAwait(false))
            overdue.Add(item);

        var lines = items
            .GroupByPriority()
            .Select(g => $"{g.Key,-8} {g.Count(),3} item(s)")
            .Prepend($"Task board report — {now:yyyy-MM-dd HH:mm}")
            .Append($"Overdue: {string.Join(", ", overdue.Select(o => $"#{o.Id}"))}")
            .Append($"Completion: {items.CompletionRatio():P0}");

        return string.Join(Environment.NewLine, lines);
    }

    public async IAsyncEnumerable<WorkItem> StreamAsync(
        DateTime now,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        if (_repository is InMemoryTaskRepository memory)
        {
            await foreach (var item in memory.StreamOverdueAsync(now, ct).ConfigureAwait(false))
                yield return item;
            yield break;
        }

        foreach (var item in await _repository.GetAllAsync(ct).ConfigureAwait(false))
        {
            if (item.IsOverdue(now))
                yield return item;
        }
    }

    public string Classify(object? value) => value switch
    {
        null => "nothing",
        WorkItem { Priority: Priority.Critical } item => $"critical: {item.Title}",
        WorkItem item when item.Assignee is not null => $"assigned to {item.Assignee}",
        WorkItem item => $"unassigned #{item.Id}",
        int n and > 100 => "large number",
        int n => $"number {n}",
        string { Length: 0 } => "empty text",
        string s => $"text ({s.Length})",
        _ => value.GetType().Name,
    };

    private void Notify(string message)
    {
        foreach (var listener in _listeners)
            listener(message);
    }

    public static IReadOnlyDictionary<string, int> CountByPriority(IEnumerable<WorkItem> items)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var key = item.Priority.ToString();
            result[key] = result.TryGetValue(key, out var current) ? current + 1 : 1;
        }
        return result;
    }
}
