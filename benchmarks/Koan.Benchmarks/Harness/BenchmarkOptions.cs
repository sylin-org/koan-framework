namespace Koan.Benchmarks.Harness;

internal enum BenchmarkMode
{
    Smoke,
    Full
}

/// <summary>The parsed command line. Unknown arguments are an error rather than a silent default.</summary>
internal sealed class BenchmarkOptions
{
    public BenchmarkMode Mode { get; private set; } = BenchmarkMode.Smoke;
    public string? OutputDirectory { get; private set; }
    public string? Commit { get; private set; }
    public string? Filter { get; private set; }
    public string? StartupApp { get; private set; }
    public string? AotExecutable { get; private set; }
    public string? AotUnavailableReason { get; private set; }
    public bool ShowHelp { get; private set; }

    public string ModeName => Mode == BenchmarkMode.Full ? "full" : "smoke";

    public bool Includes(string group)
        => Filter is null || group.Contains(Filter, StringComparison.OrdinalIgnoreCase);

    public static BenchmarkOptions Parse(IReadOnlyList<string> args)
    {
        var options = new BenchmarkOptions();
        var smoke = false;
        var full = false;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--smoke":
                    smoke = true;
                    break;
                case "--full":
                    full = true;
                    break;
                case "--output":
                    options.OutputDirectory = Value(args, ref i, arg);
                    break;
                case "--commit":
                    options.Commit = Value(args, ref i, arg);
                    break;
                case "--filter":
                    options.Filter = Value(args, ref i, arg);
                    break;
                case "--startup-app":
                    options.StartupApp = Value(args, ref i, arg);
                    break;
                case "--aot-exe":
                    options.AotExecutable = Value(args, ref i, arg);
                    break;
                case "--aot-unavailable":
                    options.AotUnavailableReason = Value(args, ref i, arg);
                    break;
                case "--help":
                case "-h":
                case "-?":
                    options.ShowHelp = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown argument '{arg}'. Run with --help for the accepted arguments.");
            }
        }

        if (smoke && full)
            throw new ArgumentException("Pass either --smoke or --full, not both.");

        options.Mode = full ? BenchmarkMode.Full : BenchmarkMode.Smoke;
        return options;
    }

    private static string Value(IReadOnlyList<string> args, ref int index, string name)
    {
        if (index + 1 >= args.Count || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"{name} requires a value.");
        index++;
        return args[index];
    }

    public const string Usage = """
        Koan.Benchmarks - deterministic stopwatch benchmarks for Koan (see benchmarks/README.md)

          --smoke                 every scenario with small iteration counts (default)
          --full                  every scenario with large iteration counts, plus NativeAOT startup
          --output <dir>          write summary.json and summary.md to <dir>
          --commit <sha>          record the measured commit in the summary
          --filter <text>         run only scenario groups whose name contains <text>
                                  (http-pipeline, query-projection, search, startup)
          --startup-app <dll>     the web app the JIT cold-start case launches
                                  (default: the GardenCoop.C01 sample built with this project)
          --aot-exe <path>        a NativeAOT publish of that app, measured in --full
          --aot-unavailable <why> record why no NativeAOT executable was supplied
          --help                  show this text

        Exit codes: 0 every case measured or skipped by design, 1 fatal error, 2 a case failed.
        """;
}
