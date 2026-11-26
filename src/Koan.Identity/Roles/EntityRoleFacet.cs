using Koan.Identity.Roles;

namespace Koan.Data.Core.Model;

public static class EntityRoleExtensions
{
    private static readonly RoleLifecycleBuilder _role = new();

    extension(Entity)
    {
        public static RoleLifecycleBuilder Role => _role;
    }
}
