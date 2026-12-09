using Xunit;

// Serial by design (R103): the jobs ledger is one table per backend and the harness clears it between specs
// (JobsHarness.ClearLedgerRows), so classes sharing the backend would clear each other's rows. The isolation is by
// backend, not by data.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
