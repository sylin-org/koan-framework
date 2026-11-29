// The AddKoan() host attaches a process-wide AppHost, and activation specs set and restore process environment
// variables (OPENAI_API_KEY, GLM_API_KEY, ZHIPU_API_KEY), so specs in this assembly run one at a time.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
