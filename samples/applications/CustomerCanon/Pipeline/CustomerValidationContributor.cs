using System.Text.RegularExpressions;
using CustomerCanon.Domain;
using Koan.Canon;

namespace CustomerCanon.Pipeline;

internal sealed partial class CustomerValidationContributor : ICanonPipelineContributor<Customer>
{
    public CanonPipelinePhase Phase => CanonPipelinePhase.Validation;

    public ValueTask<CanonizationEvent?> Execute(
        CanonPipelineContext<Customer> context,
        CancellationToken cancellationToken)
    {
        var c = context.Entity;
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(c.Email)) errors.Add("Email is required");
        else if (!EmailRegex().IsMatch(c.Email)) errors.Add($"Invalid email format: {c.Email}");
        if (string.IsNullOrWhiteSpace(c.FirstName)) errors.Add("FirstName is required");
        if (string.IsNullOrWhiteSpace(c.LastName)) errors.Add("LastName is required");
        if (!string.IsNullOrWhiteSpace(c.Phone) && (!c.Phone.StartsWith('+') || c.Phone.Count(char.IsDigit) is < 10 or > 15))
            errors.Add($"Invalid phone format: {c.Phone}");

        if (errors.Count == 0) return ValueTask.FromResult<CanonizationEvent?>(null);

        context.Metadata.State = context.Metadata.State with
        {
            Lifecycle = CanonLifecycle.Withdrawn,
            Readiness = CanonReadiness.Degraded
        };

        return ValueTask.FromResult<CanonizationEvent?>(new CanonizationEvent
        {
            Phase = Phase,
            StageStatus = CanonStageStatus.Failed,
            CanonState = context.Metadata.State,
            OccurredAt = DateTimeOffset.UtcNow,
            Message = "Customer validation failed",
            Detail = string.Join("; ", errors)
        });
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.IgnoreCase)]
    private static partial Regex EmailRegex();
}
