namespace Koan.Data.Core.Outbox;

/// <summary>
/// Controls whether transactional side-effects use the entity-backed outbox.
/// </summary>
public enum OutboxMode
{
    /// <summary>Use the outbox automatically when an uncommitted transaction targets a durable data adapter.</summary>
    Auto = 0,

    /// <summary>Always use the outbox inside uncommitted transactions, including in-memory and JSON adapters.</summary>
    Enabled = 1,

    /// <summary>Never use the outbox; fall back to in-memory post-commit callbacks.</summary>
    Disabled = 2
}

/// <summary>
/// Lifecycle status of a <see cref="KoanOutboxEntry"/>.
/// </summary>
public enum OutboxStatus
{
    Pending = 0,
    Dispatched = 1,
    Dead = 2
}

/// <summary>
/// Configuration for the framework-owned transactional outbox (<c>Koan:Data:Outbox</c>).
/// </summary>
public sealed class OutboxOptions
{
    public const string SectionPath = "Koan:Data:Outbox";

    public OutboxMode Mode { get; set; } = OutboxMode.Auto;
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(15);
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(60);
    public int MaxAttempts { get; set; } = 8;
    public int BatchSize { get; set; } = 64;
    public bool EnableSweeper { get; set; } = true;
}
