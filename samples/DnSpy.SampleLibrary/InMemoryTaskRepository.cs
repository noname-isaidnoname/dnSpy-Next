using System.Collections.Concurrent;

namespace DnSpy.SampleLibrary;

/// <summary>Thread-safe in-memory task repository used by the sample app.</summary>
public sealed class InMemoryTaskRepository : ITaskRepository
{
    private readonly ConcurrentDictionary<int, WorkItem> _items = new();
    private int _nextId;

    public event EventHandler<WorkItem>? ItemAdded;
    public event EventHandler<int>? ItemRemoved;

    public int Count => _items.Count;

    public Task<IReadOnlyList<WorkItem>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<WorkItem> snapshot = _items.Values.OrderBy(i => i.Id).ToArray();
        return Task.FromResult(snapshot);
    }

    public Task<WorkItem?> FindAsync(int id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _items.TryGetValue(id, out var item);
        return Task.FromResult(item);
    }

    public Task AddAsync(WorkItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();
        if (item.Id == 0)
            item.Id = Interlocked.Increment(ref _nextId);
        if (!_items.TryAdd(item.Id, item))
            throw new InvalidOperationException($"An item with id {item.Id} already exists.");
        ItemAdded?.Invoke(this, item);
        return Task.CompletedTask;
    }

    public Task<bool> RemoveAsync(int id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var removed = _items.TryRemove(id, out _);
        if (removed)
            ItemRemoved?.Invoke(this, id);
        return Task.FromResult(removed);
    }

    public async IAsyncEnumerable<WorkItem> StreamOverdueAsync(
        DateTime now,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var item in await GetAllAsync(cancellationToken).ConfigureAwait(false))
        {
            await Task.Yield();
            if (item.IsOverdue(now))
                yield return item;
        }
    }
}

public static class TaskBoardExtensions
{
    public static IEnumerable<IGrouping<Priority, WorkItem>> GroupByPriority(this IEnumerable<WorkItem> items) =>
        items.GroupBy(i => i.Priority).OrderByDescending(g => g.Key);

    public static double CompletionRatio(this IEnumerable<WorkItem> items)
    {
        var all = items.ToList();
        return all.Count == 0 ? 0 : all.Count(i => i.Priority == Priority.Low) / (double)all.Count;
    }

    public static string Describe(this WorkItem item) => $"{item} assigned to {item.Assignee ?? "nobody"}";
}
