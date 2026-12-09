using Xunit;

// Serial by design: each spec's four replicas contend for one SQLite file on purpose, and a second spec alongside would add uncontrolled contention to the one being proven.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
