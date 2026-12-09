using Koan.Data.Core.Model;

namespace Koan.Jobs.Adapter.Sqlite.Tests.Specs;

/// <summary>Greets and counts its runs on its own row, so specs that run side by side never read each other's count
/// (the shared kit's jobs count in statics, which only the behavior suite, one spec at a time, may read).</summary>
public sealed class CountedJob : Entity, IKoanJob<CountedJob>
{
    public string Name { get; set; } = "";
    public string? Greeting { get; set; }
    public int Runs { get; set; }

    public static Task Execute(CountedJob job, JobContext ctx, CancellationToken ct)
    {
        job.Runs++;
        job.Greeting = $"Hello, {job.Name}";
        return Task.CompletedTask;
    }
}

/// <summary>A <see cref="CountedJob"/> that coalesces duplicate submissions by its key.</summary>
[JobIdempotent(nameof(Key))]
public sealed class CountedOnceJob : Entity, IKoanJob<CountedOnceJob>
{
    public string Key { get; set; } = "";
    public int Runs { get; set; }

    public static Task Execute(CountedOnceJob job, JobContext ctx, CancellationToken ct)
    {
        job.Runs++;
        return Task.CompletedTask;
    }
}
