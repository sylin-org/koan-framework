namespace Koan.Benchmarks.Harness;

/// <summary>Every dataset shape, iteration count, path and exit code the harness uses, in one place.</summary>
internal static class BenchmarkConstants
{
    public const string ToolName = "Koan.Benchmarks";
    public const int SummarySchema = 1;
    public const string SummaryJsonFile = "summary.json";
    public const string SummaryMarkdownFile = "summary.md";
    public const string WorkspaceFolder = "koan-benchmarks";

    /// <summary>Non-production (relational DDL allowed) and not Development (no self-orchestration heuristics).</summary>
    public const string HostEnvironment = "Test";

    /// <summary>The data source every scenario host configures and a vector space is declared on.</summary>
    public const string DefaultSource = "Default";

    /// <summary>Fixed seed: every run generates byte-identical datasets.</summary>
    public const int Seed = 20_261_201;

    public static class ExitCodes
    {
        public const int Success = 0;
        public const int Fatal = 1;
        public const int CaseFailed = 2;
    }

    public static class Groups
    {
        public const string HttpPipeline = "http-pipeline";
        public const string QueryProjection = "query-projection";
        public const string Search = "search";
        public const string Startup = "startup";
    }

    public static class Http
    {
        public const int Customers = 1_000;
        public const int ListPageSize = 50;
        public const int RotatingIds = 100;
        public const string KoanRoute = "api/bench/customers";
        public const string RawRoute = "raw/customers";
        public const string RawTable = "raw_customers";
        public const string KoanTable = "bench_customers";

        /// <summary>The domain every seeded email carries; a redacted answer never contains it.</summary>
        public const string EmailDomain = "@redaction-check.invalid";

        /// <summary>
        /// Switches the seeded file to the journal mode Koan's SQLite posture applies (<c>SqliteOptions.JournalMode</c>
        /// defaults to WAL). The mode persists in the file, so the raw cases read it the way Koan does.
        /// </summary>
        public const string WalJournalPragma = "PRAGMA journal_mode=WAL;";

        /// <summary>The JSON property a get-by-id answer names its entity by.</summary>
        public const string IdProperty = "id";

        /// <summary>The JSON property a paged envelope (when a collection is not a bare array) carries its page in.</summary>
        public const string ItemsProperty = "items";
    }

    public static class Query
    {
        public const int Rows = 5_000;
        public const int Categories = 20;
        public const string DocumentTable = "catalog_documents";
        public const string ColumnsTable = "catalog_columns";
    }

    public static class Search
    {
        public const int Rows = 10_000;
        public const int Limit = 20;
        public const int TitleWords = 6;
        public const int BodyWords = 40;
        public const string SearchableTable = "articles";
        public const string PlainTable = "articles_plain";

        /// <summary>Koan.Data.Core records the selected search tier as this fact code (subject <c>search:{Entity}</c>).</summary>
        public const string SearchModeFactCode = "koan.data.search.mode";
        public const string NativeFtsMode = "native-fts";
        public const string PortableMode = "portable-filter";

        public const int VectorPoints = 10_000;
        public const int VectorDimensions = 1_536;
        public const int VectorTop = 10;
        public const int VectorQueries = 16;
        public const string VectorSpace = "bench-passages";
    }

    public static class Startup
    {
        public const string SampleAssembly = "GardenCoop.C01";
        public const string ReadinessPath = "/api/garden/plots";

        /// <summary>A plot name the sample seeds at start: its presence proves the first 200 came from real work.</summary>
        public const string ReadinessMarker = "Bed 1";

        public const int PollIntervalMilliseconds = 10;
        public const int RequestTimeoutMilliseconds = 2_000;
        public const int DeadlineSeconds = 120;
        public const int ShutdownSeconds = 15;
        public const int OutputTailLines = 12;
    }

    public static class Metadata
    {
        public const string StartupProject = "KoanBenchmarkStartupProject";
        public const string Configuration = "KoanBenchmarkConfiguration";
        public const string TargetFramework = "KoanBenchmarkTargetFramework";
    }
}
