using Xunit;

// Pure specs share ProvenanceRegistry.Instance and fabricated emulator directories; run them one at a time.
// No AssemblyFixture: nothing here starts, or needs, a container.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
