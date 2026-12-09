using Koan.Testing.Containers;
using Xunit;

// ARCH-0091: one SQLite store shared across the whole assembly (a unique temp-file database created once
// before any test, deleted after all).
// Spec classes run in parallel: each boots its own host, bound to its own test flow, and keeps its rows apart by partition.
[assembly: AssemblyFixture(typeof(SqliteFixture))]
