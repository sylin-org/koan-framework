using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Koan.Benchmarks.Harness;

namespace Koan.Benchmarks.Scenarios;

/// <summary>
/// (d) Cold start: launch a small Koan web application as a fresh process and time it to its first <c>200 OK</c> from
/// an entity endpoint. The application is the GardenCoop journey sample (bare <c>AddKoan()</c>, SQLite, seeded at
/// start), first on the JIT with <c>dotnet &lt;dll&gt;</c> and, in full mode, as its NativeAOT publish. Every launch
/// gets a fresh SQLite file and content root, so each one creates its schema and seeds, as a first boot does.
/// </summary>
internal sealed class StartupScenario : IBenchmarkScenario
{
    private static readonly BenchmarkCase JitColdStart = new("startup/jit-cold-start", "JIT: `dotnet GardenCoop.C01.dll` launch to the first 200 OK on /api/garden/plots that carries the seeded plots");
    private static readonly BenchmarkCase AotColdStart = new("startup/aot-cold-start", "NativeAOT: published GardenCoop.C01 executable launch to the first 200 OK on /api/garden/plots that carries the seeded plots");

    public string Group => BenchmarkConstants.Groups.Startup;

    public string Description =>
        "JIT cold start versus NativeAOT cold start and footprint of a small Koan web app (GardenCoop.C01), " +
        "process launch to first 200 OK, polled every " +
        $"{BenchmarkConstants.Startup.PollIntervalMilliseconds} ms.";

    public IReadOnlyList<BenchmarkCase> Cases { get; } = [JitColdStart, AotColdStart];

    public async Task Run(ScenarioRun run, CancellationToken ct)
    {
        var plan = IterationPlans.ColdStart(run.Mode);

        var app = ResolveStartupApp(run.Options);
        if (app.Path is not { } appPath)
        {
            run.Fail(JitColdStart, app.Problem ?? "the startup application was not found");
        }
        else
        {
            run.Note(JitColdStart, "application", appPath);
            run.Note(JitColdStart, "framework-dependent app directory", FootprintNote(Path.GetDirectoryName(appPath)!));
            await run.MeasureTimed(JitColdStart, plan,
                i => Launch(DotnetHost(), [appPath], run, $"jit-{i}", ct), ct);
        }

        if (run.Mode != BenchmarkMode.Full)
        {
            run.NotMeasured(AotColdStart, "full mode only (NativeAOT publish takes minutes); run scripts/run-benchmarks.ps1 -Full");
            return;
        }

        if (run.Options.AotExecutable is not { } aot)
        {
            run.NotMeasured(AotColdStart, run.Options.AotUnavailableReason is { } why
                ? $"no NativeAOT executable: {why}"
                : "no --aot-exe supplied; scripts/run-benchmarks.ps1 -Full publishes one");
            return;
        }

        if (!File.Exists(aot))
        {
            run.Fail(AotColdStart, $"--aot-exe '{aot}' does not exist");
            return;
        }

        run.Note(AotColdStart, "executable", aot);
        run.Note(AotColdStart, "executable size", Bytes(new FileInfo(aot).Length));
        run.Note(AotColdStart, "publish directory", FootprintNote(Path.GetDirectoryName(Path.GetFullPath(aot))!));
        await run.MeasureTimed(AotColdStart, plan, i => Launch(aot, [], run, $"aot-{i}", ct), ct);
    }

    /// <summary>
    /// One launch. The clock starts immediately before <see cref="Process.Start()"/> and stops when the readiness
    /// endpoint first answers 200 with the seeded <see cref="BenchmarkConstants.Startup.ReadinessMarker"/> in its body
    /// (a 200 before seeding finished does not count); polling adds up to one poll interval of resolution. The process
    /// is then killed and its workspace deleted outside the measured span.
    /// </summary>
    private static async Task<long> Launch(
        string fileName,
        IReadOnlyList<string> arguments,
        ScenarioRun run,
        string launchName,
        CancellationToken ct)
    {
        var workspace = Path.Combine(run.Workspace, launchName);
        Directory.CreateDirectory(workspace);
        var port = FreeLoopbackPort();
        var baseAddress = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}";

        var start = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workspace,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["ASPNETCORE_URLS"] = baseAddress;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = BenchmarkConstants.HostEnvironment;
        start.Environment["DOTNET_ENVIRONMENT"] = BenchmarkConstants.HostEnvironment;
        start.Environment["Koan__Environment"] = BenchmarkConstants.HostEnvironment;
        start.Environment["Koan__Data__Sqlite__ConnectionString"] = $"Data Source={Path.Combine(workspace, "startup.db")}";
        start.Environment["Logging__LogLevel__Default"] = "Warning";
        start.Environment["DOTNET_NOLOGO"] = "1";

        var tail = new ConcurrentQueue<string>();
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, line) => Keep(tail, line.Data);
        process.ErrorDataReceived += (_, line) => Keep(tail, line.Data);

        using var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromMilliseconds(BenchmarkConstants.Startup.RequestTimeoutMilliseconds),
            PooledConnectionLifetime = TimeSpan.Zero,
        };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(baseAddress),
            Timeout = TimeSpan.FromMilliseconds(BenchmarkConstants.Startup.RequestTimeoutMilliseconds),
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(BenchmarkConstants.Startup.DeadlineSeconds));

        var started = Stopwatch.GetTimestamp();
        if (!process.Start()) throw new InvalidOperationException($"'{fileName}' did not start.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            while (true)
            {
                if (process.HasExited)
                    throw new InvalidOperationException(
                        $"the application exited with code {process.ExitCode} before answering 200. Last output: {Tail(tail)}");

                deadline.Token.ThrowIfCancellationRequested();
                // Ready means the sample's startup work is visible: a 200 that does not yet carry the seeded marker is an
                // application that answered before seeding finished, so the clock keeps running.
                var answered = await TryReady(client, deadline.Token);
                if (answered is { } body && body.Contains(BenchmarkConstants.Startup.ReadinessMarker, StringComparison.Ordinal))
                    return Stopwatch.GetTimestamp() - started;

                await Task.Delay(BenchmarkConstants.Startup.PollIntervalMilliseconds, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"no 200 carrying '{BenchmarkConstants.Startup.ReadinessMarker}' from {BenchmarkConstants.Startup.ReadinessPath} within {BenchmarkConstants.Startup.DeadlineSeconds} s. Last output: {Tail(tail)}");
        }
        finally
        {
            await Stop(process);
            TryDelete(workspace);
        }
    }

    /// <summary>The body of a 200 from the readiness endpoint, or null while the application is not answering yet.</summary>
    private static async Task<string?> TryReady(HttpClient client, CancellationToken ct)
    {
        try
        {
            using var response = await client.GetAsync(BenchmarkConstants.Startup.ReadinessPath, ct);
            if (response.StatusCode != HttpStatusCode.OK) return null;
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            // A single request timed out while the application was still starting.
            return null;
        }
    }

    private static async Task Stop(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(BenchmarkConstants.Startup.ShutdownSeconds));
            await process.WaitForExitAsync(wait.Token);
        }
        catch (InvalidOperationException)
        {
            // The process never started or has already been reaped.
        }
        catch (OperationCanceledException)
        {
            // It did not exit in time; the workspace delete below is best effort.
        }
    }

    private static (string? Path, string? Problem) ResolveStartupApp(BenchmarkOptions options)
    {
        if (options.StartupApp is { } explicitPath)
        {
            var full = Path.GetFullPath(explicitPath);
            return File.Exists(full) ? (full, null) : (null, $"--startup-app '{full}' does not exist");
        }

        var project = Metadata(BenchmarkConstants.Metadata.StartupProject);
        var configuration = Metadata(BenchmarkConstants.Metadata.Configuration);
        var framework = Metadata(BenchmarkConstants.Metadata.TargetFramework);
        if (project is null || configuration is null || framework is null)
            return (null, "the build did not record the startup sample's location; pass --startup-app <dll>");

        var directory = Path.GetDirectoryName(project)!;
        var fileName = BenchmarkConstants.Startup.SampleAssembly + ".dll";
        var conventional = Path.Combine(directory, "bin", configuration, framework, fileName);
        if (File.Exists(conventional)) return (conventional, null);

        // A platform-specific build (bin/x64/Release/...) is the same configuration's output under another folder.
        var bin = Path.Combine(directory, "bin");
        var candidate = Directory.Exists(bin)
            ? Directory.EnumerateFiles(bin, fileName, SearchOption.AllDirectories)
                .Where(path => path.Contains($"{Path.DirectorySeparatorChar}{configuration}{Path.DirectorySeparatorChar}{framework}{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}publish{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(path => File.GetLastWriteTimeUtc(path))
                .FirstOrDefault()
            : null;
        return candidate is not null
            ? (candidate, null)
            : (null, $"{fileName} ({configuration}) not found under {bin}; build Koan.Benchmarks (it builds the sample) or pass --startup-app");
    }

    /// <summary>The <c>dotnet</c> host that is running this process when there is one, otherwise the one on PATH.</summary>
    private static string DotnetHost()
    {
        var current = Environment.ProcessPath;
        if (current is not null &&
            string.Equals(Path.GetFileNameWithoutExtension(current), "dotnet", StringComparison.OrdinalIgnoreCase))
            return current;
        return Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host)
            ? host
            : "dotnet";
    }

    private static string? Metadata(string key)
        => typeof(StartupScenario).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, key, StringComparison.Ordinal))
            ?.Value;

    private static int FreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>Total size of a directory's files, symbols excluded, with the file count.</summary>
    private static string FootprintNote(string directory)
    {
        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) &&
                           !path.EndsWith(".dbg", StringComparison.OrdinalIgnoreCase))
            .Select(path => new FileInfo(path).Length)
            .ToArray();
        return $"{Bytes(files.Sum())} in {files.Length} files (symbols excluded)";
    }

    private static string Bytes(long bytes)
        => (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    private static void Keep(ConcurrentQueue<string> tail, string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        tail.Enqueue(line);
        while (tail.Count > BenchmarkConstants.Startup.OutputTailLines && tail.TryDequeue(out _))
        {
        }
    }

    private static string Tail(ConcurrentQueue<string> tail)
        => tail.IsEmpty ? "(none)" : Failures.Truncate(string.Join(" / ", tail));

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // A just-killed process can hold a handle for a moment; the run's workspace is removed at the end.
        }
        catch (UnauthorizedAccessException)
        {
            // As above.
        }
    }
}
