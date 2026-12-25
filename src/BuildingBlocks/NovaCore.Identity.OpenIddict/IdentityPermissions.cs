using NovaCore.AspNetCore.Authorization;

namespace NovaCore.Identity.OpenIddict;

/// <summary>The permissions of the provider's admin API. Format: <c>module:resource:action</c>.</summary>
internal static class IdentityPermissions
{
    public const string Group = "Identity";

    /// <summary>Every permission of the provider starts with it.</summary>
    public const string Prefix = "identity:";

    public const string UsersRead = "identity:users:read";
    public const string UsersManage = "identity:users:manage";
    public const string RolesRead = "identity:roles:read";
    public const string RolesManage = "identity:roles:manage";
    public const string InvitationsCreate = "identity:invitations:create";
}

/// <summary>
/// The names of the two roles the seed (<c>Identity:Seed:SeedOnStartup</c>) creates, for code that gives an account one of
/// them or asks for its members. Guard an endpoint with a permission, not with a role.
/// </summary>
public static class IdentityRoles
{
    /// <summary>
    /// Holds every permission the modules declare: the permission resolver grants them to its members who have two-factor
    /// authentication on, whether or not the seed has written them on the role yet.
    /// </summary>
    public const string Administrator = "Administrator";

    /// <summary>
    /// Every registered or invited account: the permissions <c>Identity:Seed:UserPermissions</c> lists, none of the admin ones.
    /// </summary>
    public const string User = "User";
}

internal sealed class IdentityPermissionProvider : IPermissionDefinitionProvider
{
    public IReadOnlyCollection<PermissionDefinition> GetPermissions() =>
    [
        new(IdentityPermissions.UsersRead, "View users", IdentityPermissions.Group),
        new(IdentityPermissions.UsersManage, "Manage users (roles, lockout)", IdentityPermissions.Group),
        new(IdentityPermissions.RolesRead, "View roles", IdentityPermissions.Group),
        new(IdentityPermissions.RolesManage, "Manage roles & their permissions", IdentityPermissions.Group),
        new(IdentityPermissions.InvitationsCreate, "Invite people to create an account", IdentityPermissions.Group)
    ];
}
