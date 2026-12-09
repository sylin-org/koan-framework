using Xunit;

// Serial by design (R103): this suite is a Docker lane run by script; it starts and stops whole stacks that share one daemon, ports and names.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
