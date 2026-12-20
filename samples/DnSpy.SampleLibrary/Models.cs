namespace DnSpy.SampleLibrary;

/// <summary>Describes a unit of work tracked by the sample task board.</summary>
public sealed class WorkItem
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string? Assignee { get; set; }
    public Priority Priority { get; set; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public List<string> Tags { get; } = new();

    public WorkItem(int id, string title, Priority priority = Priority.Normal)
    {
        Id = id;
        Title = title;
        Priority = priority;
    }

    public bool IsOverdue(DateTime now) => Priority >= Priority.High && now - CreatedAt > TimeSpan.FromDays(7);

    public override string ToString() => $"#{Id} [{Priority}] {Title}";
}

public enum Priority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Critical = 3,
}

public interface ITaskRepository
{
    Task<IReadOnlyList<WorkItem>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<WorkItem?> FindAsync(int id, CancellationToken cancellationToken = default);
    Task AddAsync(WorkItem item, CancellationToken cancellationToken = default);
    Task<bool> RemoveAsync(int id, CancellationToken cancellationToken = default);
}
