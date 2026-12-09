using Koan.Identity.Sqlite.Tests;
using Xunit;

namespace Koan.Identity.Sqlite.Saturation;

/// <summary>
/// The role claims at real size (TEST-0004 Saturation tier). The Contract suite proves each just past the bound it
/// depends on (a page, a cache); these run the same claims, from the same bodies, at thousands.
/// </summary>
public sealed class RoleCrowdSaturationSpec
{
    [Fact(DisplayName = "Identity/Sqlite: five thousand members join one role, each by one row, and each is evaluated")]
    public Task Five_thousand_members_join_one_role() => RoleCrowds.MembersJoinOneRole(members: 5000, pageSize: 100);

    [Fact(DisplayName = "Identity/Sqlite: two thousand resources with an everyone overwrite evaluate through small caches")]
    public Task Two_thousand_resources_each_with_an_everyone_overwrite()
        => RoleCrowds.ManyResourcesEachWithAnEveryoneOverwrite(resources: 2000, cache: 64, pageSize: 100, crowdedPeople: 300);
}
