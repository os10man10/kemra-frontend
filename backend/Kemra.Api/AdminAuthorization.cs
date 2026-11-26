namespace Kemra.Api;

/// <summary>
/// Single source of truth for the launch admin role. The role is referenced by the
/// authorization policy; it is never created or assigned by this schema/auth slice.
/// </summary>
public static class AdminRoles
{
    public const string Owner = "Owner";
}

/// <summary>Name of the single launch policy that guards future admin endpoints.</summary>
public static class AdminPolicies
{
    public const string OwnerOnly = "AdminOwnerOnly";
}
