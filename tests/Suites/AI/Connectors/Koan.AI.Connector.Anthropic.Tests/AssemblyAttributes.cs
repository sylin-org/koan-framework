// The AddKoan() host cells attach a process-default AppHost and some cells change ANTHROPIC_API_KEY for the
// process, so specs in this assembly run one at a time.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
