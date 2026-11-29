// The host specs bind one real AddKoan() host as the process-global AppHost.Current, and a hostless provider spec
// that leaves BucketPrefix unset must not observe that host's application identity. Running classes in parallel
// would let either leak into the other, so the assembly runs sequentially (each spec still owns its own oracle).
[assembly: CollectionBehavior(DisableTestParallelization = true)]
