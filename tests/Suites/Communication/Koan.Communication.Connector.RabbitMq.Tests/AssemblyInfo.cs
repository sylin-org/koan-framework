using Xunit;

// Serial by design (R103): each spec class owns a container through IClassFixture and its channels and queues are named by the
// connector under test, so classes are isolated by container rather than by data; the one Docker daemon starting them together is
// the singular resource (R70 handshake timeouts).
[assembly: CollectionBehavior(DisableTestParallelization = true)]
