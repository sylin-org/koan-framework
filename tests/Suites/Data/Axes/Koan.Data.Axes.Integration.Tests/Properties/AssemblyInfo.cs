using Koan.Testing.Containers;
using Xunit;

// ARCH-0091: one SQLite store shared across the assembly; spec classes run in parallel, each on its own host
// and its own partitions. The discoverable [DataAxis] types (ArchivedAxis, RegionAxis) are
// AppliesTo-gated to their own marker attributes, so each spec sees only the axes its entities opt into.
[assembly: AssemblyFixture(typeof(SqliteFixture))]
