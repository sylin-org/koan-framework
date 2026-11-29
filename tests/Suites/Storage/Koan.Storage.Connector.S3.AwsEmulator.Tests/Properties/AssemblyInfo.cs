using Koan.Testing.Containers;

// STOR-0013 / ARCH-0091: one AWS Emulator container (image built from AWS's documented Dockerfile) shared across the
// assembly, started before any test and disposed after all. Specs isolate by a fresh bucket prefix each; they run
// sequentially so a slow emulator cannot turn one spec's timing into another's failure.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AssemblyFixture(typeof(AwsEmulatorFixture))]
