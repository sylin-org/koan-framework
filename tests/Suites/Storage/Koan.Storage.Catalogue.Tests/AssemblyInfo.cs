using Xunit;

// Each host binds the process-wide ambient host its background workers' Entity statics resolve; keep runs serial.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
