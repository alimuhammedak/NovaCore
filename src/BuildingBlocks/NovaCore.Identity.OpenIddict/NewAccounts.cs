using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace NovaCore.Identity.OpenIddict;

/// <summary>Stores a new account together with its first role.</summary>
internal static class NewAccounts
{
    /// <summary>
    /// Creates <paramref name="user"/>, with <paramref name="password"/> unless it is null, as a member of
    /// <paramref name="roleName"/> when that role exists. The user store's save of the account writes the role with it, so
    /// no account is left without the role, which nobody would give it later. A result that isn't a success stored neither.
    /// </summary>
    public static async Task<IdentityResult> CreateInRoleAsync(
        this UserManager<ApplicationUser> users, IdentityServerDbContext store, ApplicationUser user, string? password, string roleName)
    {
        var normalizedName = users.NormalizeName(roleName);
        var roleId = await store.Roles
            .Where(role => role.NormalizedName == normalizedName)
            .Select(role => (Guid?)role.Id)
            .SingleOrDefaultAsync();
        var membership = roleId is { } id
            ? store.UserRoles.Add(new IdentityUserRole<Guid> { UserId = user.Id, RoleId = id })
            : null;

        var succeeded = false;
        try
        {
            var created = password is null ? await users.CreateAsync(user) : await users.CreateAsync(user, password);
            succeeded = created.Succeeded;
            return created;
        }
        finally
        {
            // Refused or lost: a later save of this context must not send the role of an account that isn't there.
            if (!succeeded && membership is not null)
                membership.State = EntityState.Detached;
        }
    }
}
