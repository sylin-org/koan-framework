using Xunit;

// Pure specs share fabricated emulator directories; run them one at a time.
// No AssemblyFixture: nothing here starts, or needs, a container.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
