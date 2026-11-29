// The Ai facade, AppHost, and the Gemini key environment variables are process-wide; specs run one at a time.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
