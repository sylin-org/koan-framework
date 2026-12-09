using Koan.Testing.Containers;
using Xunit;

// ARCH-0091: one SQLite store shared across the assembly; spec classes run in parallel, each on its own host
// and its own partitions.
[assembly: AssemblyFixture(typeof(SqliteFixture))]
