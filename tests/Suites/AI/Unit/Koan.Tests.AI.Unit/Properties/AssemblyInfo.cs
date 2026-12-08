using Xunit;

// This project mutates process-global state: Koan.AI.Client.With(...) sets the ambient
// AppHost pipeline, AiCategoryScope establishes an ambient routing scope, and Ai.Sources.Reset()
// clears a process-wide source list. Disable cross-class parallelization so these globals are not
// corrupted by concurrent tests.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
