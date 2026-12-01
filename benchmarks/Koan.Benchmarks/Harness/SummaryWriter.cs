using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Koan.Benchmarks.Harness;

/// <summary>One scenario group's results, in declared order.</summary>
internal sealed record GroupResult(string Group, string Description, IReadOnlyList<CaseResult> Cases);

/// <summary>Everything one run produced.</summary>
internal sealed record RunSummary(
    string Mode,
    string? Commit,
    string? Filter,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc,
    RunEnvironment Environment,
    IReadOnlyList<GroupResult> Groups)
{
    public IEnumerable<CaseResult> AllCases => Groups.SelectMany(static group => group.Cases);

    /// <summary>The summed measured-loop time of every case: the figure the smoke budget bounds.</summary>
    public double MeasurementSeconds => AllCases.Sum(static result => result.Stats?.MeasuredSeconds ?? 0);
}

/// <summary>Writes <c>summary.json</c> (machine-readable) and <c>summary.md</c> (for people) for one run.</summary>
internal static class SummaryWriter
{
    public static (string Json, string Markdown) Write(RunSummary summary, string directory)
    {
        Directory.CreateDirectory(directory);
        var json = Path.Combine(directory, BenchmarkConstants.SummaryJsonFile);
        var markdown = Path.Combine(directory, BenchmarkConstants.SummaryMarkdownFile);
        File.WriteAllBytes(json, Json(summary));
        File.WriteAllText(markdown, Markdown(summary), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return (json, markdown);
    }

    public static byte[] Json(RunSummary summary)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema", BenchmarkConstants.SummarySchema);
            writer.WriteString("tool", BenchmarkConstants.ToolName);
            writer.WriteString("mode", summary.Mode);
            WriteNullable(writer, "commit", summary.Commit);
            WriteNullable(writer, "filter", summary.Filter);
            writer.WriteString("startedAtUtc", summary.StartedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("finishedAtUtc", summary.FinishedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteNumber("wallSeconds", Math.Round((summary.FinishedAtUtc - summary.StartedAtUtc).TotalSeconds, 3));
            writer.WriteNumber("measurementSeconds", Math.Round(summary.MeasurementSeconds, 3));

            var environment = summary.Environment;
            writer.WriteStartObject("machine");
            writer.WriteString("processor", environment.Processor);
            writer.WriteNumber("logicalProcessors", environment.LogicalProcessors);
            writer.WriteString("architecture", environment.Architecture);
            if (environment.AvailableMemoryBytes is { } memory) writer.WriteNumber("availableMemoryBytes", memory);
            else writer.WriteNull("availableMemoryBytes");
            writer.WriteEndObject();

            writer.WriteString("os", environment.OperatingSystem);
            writer.WriteStartObject("dotnet");
            writer.WriteString("runtime", environment.Runtime);
            writer.WriteString("runtimeIdentifier", environment.RuntimeIdentifier);
            writer.WriteString("buildConfiguration", environment.BuildConfiguration);
            writer.WriteBoolean("serverGc", environment.ServerGc);
            writer.WriteString("gcLatencyMode", environment.GcLatencyMode);
            writer.WriteEndObject();

            writer.WriteStartArray("groups");
            foreach (var group in summary.Groups)
            {
                writer.WriteStartObject();
                writer.WriteString("group", group.Group);
                writer.WriteString("description", group.Description);
                writer.WriteStartArray("cases");
                foreach (var result in group.Cases) WriteCase(writer, result);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private static void WriteCase(Utf8JsonWriter writer, CaseResult result)
    {
        writer.WriteStartObject();
        writer.WriteString("id", result.Case.Id);
        writer.WriteString("title", result.Case.Title);
        writer.WriteString("status", result.StatusName);
        WriteNullable(writer, "reason", result.Reason);
        if (result.Stats is { } stats)
        {
            writer.WriteStartObject("stats");
            writer.WriteNumber("warmup", stats.Warmup);
            writer.WriteNumber("samples", stats.Samples);
            WriteNullable(writer, "opsPerSecond", stats.OpsPerSecond, 2);
            writer.WriteNumber("meanMs", Math.Round(stats.MeanMs, 4));
            writer.WriteNumber("p50Ms", Math.Round(stats.P50Ms, 4));
            writer.WriteNumber("p95Ms", Math.Round(stats.P95Ms, 4));
            writer.WriteNumber("p99Ms", Math.Round(stats.P99Ms, 4));
            writer.WriteNumber("minMs", Math.Round(stats.MinMs, 4));
            writer.WriteNumber("maxMs", Math.Round(stats.MaxMs, 4));
            WriteNullable(writer, "allocatedBytesPerOp", stats.AllocatedBytesPerOp, 0);
            WriteNullable(writer, "allocationScope", stats.AllocationScope);
            if (stats.Gen0Collections is { } gen0) writer.WriteNumber("gen0Collections", gen0);
            if (stats.Gen1Collections is { } gen1) writer.WriteNumber("gen1Collections", gen1);
            if (stats.Gen2Collections is { } gen2) writer.WriteNumber("gen2Collections", gen2);
            writer.WriteNumber("measuredSeconds", Math.Round(stats.MeasuredSeconds, 4));
            writer.WriteEndObject();
        }
        else
        {
            writer.WriteNull("stats");
        }

        writer.WriteStartObject("notes");
        foreach (var note in result.Notes) writer.WriteString(note.Key, note.Value);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    public static string Markdown(RunSummary summary)
    {
        var environment = summary.Environment;
        var text = new StringBuilder();
        text.AppendLine("# Koan benchmark summary");
        text.AppendLine();
        text.AppendLine("| | |");
        text.AppendLine("|---|---|");
        Row(text, "Mode", summary.Mode);
        Row(text, "Commit", summary.Commit ?? "not recorded (pass --commit)");
        if (summary.Filter is not null) Row(text, "Filter", summary.Filter);
        Row(text, "Started (UTC)", summary.StartedAtUtc.ToString("u", CultureInfo.InvariantCulture));
        Row(text, "Wall time", Seconds((summary.FinishedAtUtc - summary.StartedAtUtc).TotalSeconds));
        Row(text, "Measurement time", Seconds(summary.MeasurementSeconds));
        Row(text, "Processor", $"{environment.Processor} ({environment.LogicalProcessors} logical, {environment.Architecture})");
        if (environment.AvailableMemoryBytes is { } memory) Row(text, "Memory available to GC", Bytes(memory));
        Row(text, "OS", environment.OperatingSystem);
        Row(text, ".NET", $"{environment.Runtime} ({environment.RuntimeIdentifier})");
        Row(text, "Build", environment.BuildConfiguration);
        Row(text, "GC", $"{(environment.ServerGc ? "server" : "workstation")}, {environment.GcLatencyMode}");
        text.AppendLine();
        if (!environment.IsReleaseBuild)
        {
            text.AppendLine("> **Warning:** this run used a non-Release build; its numbers are not comparable.");
            text.AppendLine();
        }

        foreach (var group in summary.Groups)
        {
            text.AppendLine($"## {group.Group}");
            text.AppendLine();
            text.AppendLine(Escape(group.Description));
            text.AppendLine();
            text.AppendLine("| Case | Status | ops/s | mean | p50 | p95 | p99 | alloc/op | samples |");
            text.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|");
            foreach (var result in group.Cases)
            {
                if (result.Stats is { } stats)
                {
                    text.AppendLine(
                        $"| `{result.Case.Id}` | measured | {Optional(stats.OpsPerSecond, "N1")} | {Ms(stats.MeanMs)} | " +
                        $"{Ms(stats.P50Ms)} | {Ms(stats.P95Ms)} | {Ms(stats.P99Ms)} | {Allocation(stats)} | " +
                        $"{stats.Samples} (+{stats.Warmup} warmup) |");
                }
                else
                {
                    var label = result.Status == CaseStatus.Failed ? "**failed**" : "not measured";
                    text.AppendLine($"| `{result.Case.Id}` | {label} | | | | | | | |");
                }
            }

            text.AppendLine();
            foreach (var result in group.Cases)
            {
                text.Append($"- `{result.Case.Id}`: {Escape(result.Case.Title)}");
                if (result.Reason is not null) text.Append($" — **{result.StatusName}:** {Escape(result.Reason)}");
                text.AppendLine();
                foreach (var note in result.Notes) text.AppendLine($"  - {Escape(note.Key)}: {Escape(note.Value)}");
            }

            text.AppendLine();
        }

        text.AppendLine("## How to read this");
        text.AppendLine();
        text.AppendLine("- Latency columns are milliseconds per operation; percentiles use the nearest-rank method, so with few samples p95/p99 are the slowest observations.");
        text.AppendLine("- `alloc/op` suffixed `(process)` is the process-wide `GC.GetTotalAllocatedBytes(true)` delta over the measured loop divided by operations (async work; includes the in-process test server and client). Suffixed `(thread)` it is `GC.GetAllocatedBytesForCurrentThread()` around each synchronous operation.");
        text.AppendLine("- Startup cases time process launch to the first `200 OK`; they have no throughput or in-process allocation figure.");
        text.AppendLine("- One machine, one process, sequential operations: this is an overhead comparison, not a load test. See `benchmarks/README.md`.");
        return text.ToString();
    }

    private static void Row(StringBuilder text, string name, string value)
        => text.AppendLine($"| {name} | {Escape(value)} |");

    private static string Escape(string value) => value.Replace("|", "\\|", StringComparison.Ordinal);

    private static string Ms(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    private static string Seconds(double value) => value.ToString("0.0", CultureInfo.InvariantCulture) + " s";

    private static string Optional(double? value, string format)
        => value is { } number ? number.ToString(format, CultureInfo.InvariantCulture) : "n/a";

    private static string Allocation(LatencyStats stats)
        => stats.AllocatedBytesPerOp is { } bytes
            ? $"{Bytes(bytes)} ({stats.AllocationScope})"
            : "n/a";

    private static string Bytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        return bytes.ToString(unit == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null) writer.WriteNull(name);
        else writer.WriteString(name, value);
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, double? value, int digits)
    {
        if (value is { } number) writer.WriteNumber(name, Math.Round(number, digits));
        else writer.WriteNull(name);
    }
}
