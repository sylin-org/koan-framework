using Xunit;

// The fail-loud boot specs (FailLoudBootSpec) arm a globally-discovered throwing KoanModule whose
// invocation flag is a process static, so a concurrent boot could flip it mid-assertion. The whole
// reflective-discovery boot suite runs serially. These specs are cheap and few; serialization is safe.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
