using CustomerCanon.Domain;
using Koan.Canon;

namespace CustomerCanon.Pipeline;

internal sealed class CustomerEnrichmentContributor : ICanonPipelineContributor<Customer>
{
    private static readonly HashSet<string> PremiumCountries = new(StringComparer.Ordinal)
        { "AU", "CA", "DE", "FR", "GB", "JP", "US" };

    public CanonPipelinePhase Phase => CanonPipelinePhase.Reconcile;

    public ValueTask<CanonizationEvent?> Execute(
        CanonPipelineContext<Customer> context,
        CancellationToken cancellationToken)
    {
        var c = context.Entity;
        c.DisplayName = $"{c.FirstName} {c.LastName}".Trim();
        if (string.IsNullOrWhiteSpace(c.DisplayName)) c.DisplayName = c.Email.Split('@')[0];

        var complete = !string.IsNullOrWhiteSpace(c.Email)
            && !string.IsNullOrWhiteSpace(c.Phone)
            && !string.IsNullOrWhiteSpace(c.FirstName)
            && !string.IsNullOrWhiteSpace(c.LastName)
            && !string.IsNullOrWhiteSpace(c.Country);
        c.AccountTier = PremiumCountries.Contains(c.Country ?? "") && complete
            ? "Premium"
            : string.IsNullOrWhiteSpace(c.Phone) ? "Basic" : "Standard";

        context.Metadata.State = context.Metadata.State with
        {
            Lifecycle = CanonLifecycle.Active,
            Readiness = CanonReadiness.Complete
        };
        context.Metadata.SetTag("enriched", "true");
        context.Metadata.SetTag("display_name", c.DisplayName);
        context.Metadata.SetTag("account_tier", c.AccountTier);

        return ValueTask.FromResult<CanonizationEvent?>(null);
    }
}
