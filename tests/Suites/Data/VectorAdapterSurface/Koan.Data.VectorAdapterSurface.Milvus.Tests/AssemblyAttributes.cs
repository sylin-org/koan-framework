// Serial by design (R103): the vector surface specs write fixed ids ("same", "durable", "warm") into one shared index of the one
// engine container and restart that container, so classes are isolated neither by data nor by container; the engine is a singular resource.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
// One pinned Milvus topology serves the provider suite.
[assembly: Xunit.AssemblyFixture(typeof(Koan.Data.VectorAdapterSurface.Milvus.Tests.MilvusTestFactory))]
