using Koan.Data.Connector.Firebird.Tests;
using Xunit;

// Spec classes run one at a time (T6 exception, an external singular resource): Firebird takes metadata locks for DDL
// across the whole database, so two classes creating or altering tables at once deadlock in the engine
// ("FbException: deadlock" on the implicit commit). Rows are still kept apart by partition; the one container is shared
// across the assembly.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AssemblyFixture(typeof(FirebirdFixture))]
