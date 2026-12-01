using Xunit;

// Each spec runs four replicas that contend for one SQLite file on purpose. Running specs side by side would add a
// second, uncontrolled source of contention (and CPU starvation) on top of the one being proven, so the assembly runs
// its specs one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
