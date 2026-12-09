using Koan.Data.Cutover.CrossProvider.Tests;
using Xunit;

// Serial by design (R103): the cutover specs move whole databases and the default route between three stores held by one fixture;
// they are isolated by database and layout, not by data, so two of them alongside would change what the other reads.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AssemblyFixture(typeof(CrossDatabaseFixture))]
