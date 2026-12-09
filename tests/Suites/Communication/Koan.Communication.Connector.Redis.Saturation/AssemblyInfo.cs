using Xunit;

// Serial by design (TEST-0004, R103): saturation measures one backend at real size, and a second class alongside would be the
// load of the one being proven. That backend is an external, singular resource.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
