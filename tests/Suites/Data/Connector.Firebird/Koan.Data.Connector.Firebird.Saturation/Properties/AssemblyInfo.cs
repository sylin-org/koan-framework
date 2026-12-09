using Koan.Testing.Containers;
using Koan.Data.Connector.Firebird.Tests;
using Xunit;

// TEST-0004: saturation runs on demand against one backing store shared across the assembly. Its classes run one at a
// time: volume specs measure one backend at real size, and a second class alongside would be the load of the one being
// proven (an external, singular resource).
[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AssemblyFixture(typeof(FirebirdFixture))]
