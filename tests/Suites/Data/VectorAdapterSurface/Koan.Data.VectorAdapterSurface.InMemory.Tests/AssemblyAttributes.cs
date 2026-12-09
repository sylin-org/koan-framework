// ARCH-0091: one shared factory per engine assembly, injected into the conformance class. The InMemory store is
// stateless across specs (each spec class boots its own host, bound to its own test flow), so classes run in parallel.
[assembly: Xunit.AssemblyFixture(typeof(Koan.Data.VectorAdapterSurface.InMemory.Tests.InMemoryVectorTestFactory))]
