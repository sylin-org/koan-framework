namespace Koan.Data.Core.Pipeline;

public sealed class TtlPurgeOptions
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);
    public int BatchSize { get; set; } = 500;
    public bool Enabled { get; set; } = true;
}
