using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

// Serial by design (R103): each spec class owns an adapter factory with its own container and resets that store before every spec,
// so classes are isolated by container, not by data; three containers starting together against one Docker daemon is the singular
// resource (R70 handshake timeouts).
[assembly: CollectionBehavior(DisableTestParallelization = true)]

[assembly: WebApplicationFactoryContentRoot(
    key: "Koan.Web.AdapterSurface.Couchbase.Tests",
    contentRootPath: ".",
    contentRootTest: "Koan.Web.AdapterSurface.Couchbase.Tests.dll",
    priority: "0")]
