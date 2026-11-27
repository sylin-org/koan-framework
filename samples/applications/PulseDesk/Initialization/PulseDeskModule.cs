using System.Security.Cryptography;
using System.Text;
using Koan.AI.Initialization;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Ordering;
using Koan.Core.Provenance;
using Koan.Data.Core;
using Koan.Identity;
using Koan.Tenancy;
using Koan.Tenancy.Initialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using IdentityEntity = Koan.Identity.Identity;
using IdentityStatus = Koan.Identity.IdentityStatus;

namespace PulseDesk.Initialization;

[After(typeof(TenancyModule))]
[After(typeof(AiModule))]
public sealed class PulseDeskModule : KoanModule
{
    public override async Task Start(IServiceProvider services, CancellationToken ct)
    {
        using (Tenant.None())
        {
            await EnsureTenant("acme", "Acme Ops", ct).ConfigureAwait(false);
            await EnsureTenant("globex", "Globex Ops", ct).ConfigureAwait(false);

            await EnsurePerson("admin", "Dev Admin", ct).ConfigureAwait(false);
            await EnsurePerson("alice", "Alice (Acme)", ct).ConfigureAwait(false);
            await EnsurePerson("bob", "Bob (Globex)", ct).ConfigureAwait(false);

            await EnsureSeat("acme", "admin", [TenancyRoles.Owner], ct).ConfigureAwait(false);
            await EnsureSeat("globex", "admin", [TenancyRoles.Owner], ct).ConfigureAwait(false);
            await EnsureSeat("acme", "alice", [TenancyRoles.Member], ct).ConfigureAwait(false);
            await EnsureSeat("globex", "bob", [TenancyRoles.Member], ct).ConfigureAwait(false);
        }
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version, "Multi-tenant B2B agentic support desk.");
        module.AddNote("Tenants 'acme' and 'globex' with dev personas (admin, alice, bob) are seeded idempotently at startup.");
    }

    private static async Task EnsureTenant(string id, string name, CancellationToken ct)
    {
        if (await TenantRecord.Get(id, ct).ConfigureAwait(false) is null)
        {
            await new TenantRecord { Id = id, Code = id, Name = name }.Save(ct).ConfigureAwait(false);
        }
    }

    private static async Task EnsurePerson(string id, string displayName, CancellationToken ct)
    {
        if (await IdentityEntity.Get(id, ct).ConfigureAwait(false) is null)
        {
            await new IdentityEntity
            {
                Id = id,
                DisplayName = displayName,
                Status = IdentityStatus.Active
            }.Save(ct).ConfigureAwait(false);
        }

        var keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
        var linkId = ExternalIdentityLink.KeyFor(id, "dev", keyHash);
        if (await ExternalIdentityLink.Get(linkId, ct).ConfigureAwait(false) is null)
        {
            await new ExternalIdentityLink
            {
                Id = linkId,
                IdentityId = id,
                Provider = "dev",
                ProviderKeyHash = keyHash
            }.Save(ct).ConfigureAwait(false);
        }
    }

    private static async Task EnsureSeat(string tenantId, string identityId, List<string> roles, CancellationToken ct)
    {
        var key = Membership.KeyFor(tenantId, identityId);
        if (await Membership.Get(key, ct).ConfigureAwait(false) is null)
        {
            await new Membership
            {
                Id = key,
                TenantId = tenantId,
                IdentityId = identityId,
                Roles = roles
            }.Save(ct).ConfigureAwait(false);
        }
    }
}
