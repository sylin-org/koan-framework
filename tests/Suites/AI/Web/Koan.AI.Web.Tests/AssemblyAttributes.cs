using Xunit;

// Every spec boots a real AddKoan() host and some push the ambient AppHost scope or drive the static
// Ai.Sources selector, so hosts must not overlap.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
