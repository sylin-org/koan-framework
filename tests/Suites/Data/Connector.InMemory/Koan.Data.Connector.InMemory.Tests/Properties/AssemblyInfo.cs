using Koan.Testing.Containers;
using Xunit;

// ARCH-0091: one dockerless in-memory fixture shared across the whole assembly (started once before any
// test, disposed after all).
// Spec classes run in parallel: each boots its own host, bound to its own test flow, and keeps its rows apart by partition.
[assembly: AssemblyFixture(typeof(InMemoryFixture))]
