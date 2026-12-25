using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using NovaCore.Abstractions.Identity;
using NovaCore.Abstractions.Pagination;
using NovaCore.AspNetCore.Authorization;
using NovaCore.AspNetCore.Identity;
using OpenIddict.Abstractions;

namespace NovaCore.Identity.OpenIddict;

/// <summary>User and role administration under <c>/api/v1/admin</c>, each endpoint guarded by a permission.</summary>
internal static class AdminEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/v1/admin").WithTags("Admin");

        admin.MapGet("/users", ListUsers)
            .WithName("AdminListUsers").WithSummary("List users (paged)")
            .RequirePermission(IdentityPermissions.UsersRead);

        admin.MapGet("/roles", ListRoles)
            .WithName("AdminListRoles").WithSummary("List roles")
            .RequirePermission(IdentityPermissions.RolesRead);

        admin.MapGet("/permissions", ListPermissions)
            .WithName("AdminListPermissions").WithSummary("List all permissions declared by modules")
            .RequirePermission(IdentityPermissions.RolesRead);

        admin.MapPost("/users/{userId:guid}/roles", AssignRole)
            .WithName("AdminAssignRole").WithSummary("Grant a role to a user (a role with identity:* permissions, Administrator included, also needs identity:roles:manage; ends the user's sessions)")
            .RequirePermission(IdentityPermissions.UsersManage);

        admin.MapDelete("/users/{userId:guid}/roles/{role}", RemoveRole)
            .WithName("AdminRemoveRole").WithSummary("Revoke a role from a user (a role with identity:* permissions, Administrator included, also needs identity:roles:manage; the last administrator keeps it)")
            .RequirePermission(IdentityPermissions.UsersManage);
    }

    internal sealed record UserSummary(Guid Id, string? Email, string? UserName, bool EmailConfirmed, bool TwoFactorEnabled, bool LockedOut);

    internal sealed record RoleSummary(Guid Id, string? Name, string? Description);

    internal sealed record PermissionGroup(string Group, IReadOnlyList<PermissionDefinition> Permissions);

    private static async Task<Ok<PagedList<UserSummary>>> ListUsers(
        UserManager<ApplicationUser> users,
        TimeProvider timeProvider,
        CancellationToken cancellationToken,
        int? page = null,
        int? pageSize = null)
    {
        var pagination = new PaginationRequest(page ?? 1, pageSize ?? PaginationRequest.DefaultPageSize);

        var query = users.Users.AsNoTracking().OrderBy(user => user.Email);
        var total = await query.LongCountAsync(cancellationToken);

        var now = timeProvider.GetUtcNow();
        var items = await query
            .Skip(pagination.Skip).Take(pagination.PageSize)
            .Select(user => new UserSummary(
                user.Id, user.Email, user.UserName, user.EmailConfirmed, user.TwoFactorEnabled,
                user.LockoutEnd != null && user.LockoutEnd > now))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new PagedList<UserSummary>(items, pagination.Page, pagination.PageSize, total));
    }

    private static async Task<Ok<List<RoleSummary>>> ListRoles(RoleManager<ApplicationRole> roles, CancellationToken cancellationToken)
    {
        var list = await roles.Roles
            .AsNoTracking()
            .Select(role => new RoleSummary(role.Id, role.Name, role.Description))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(list);
    }

    private static Ok<PermissionGroup[]> ListPermissions(IEnumerable<IPermissionDefinitionProvider> providers)
    {
        var permissions = providers
            .SelectMany(provider => provider.GetPermissions())
            .DistinctBy(permission => permission.Name, StringComparer.Ordinal)
            .GroupBy(permission => permission.Group, StringComparer.Ordinal)
            .Select(group => new PermissionGroup(group.Key, [.. group.OrderBy(permission => permission.Name, StringComparer.Ordinal)]))
            .ToArray();

        return TypedResults.Ok(permissions);
    }

    private static async Task<Results<NoContent, NotFound<MessageResponse>, ValidationProblem, ForbidHttpResult>> AssignRole(
        Guid userId,
        AssignRoleRequest request,
        UserManager<ApplicationUser> users,
        RoleManager<ApplicationRole> roles,
        ICurrentUser currentUser,
        HybridCache cache,
        IOpenIddictTokenManager tokens,
        IOpenIddictAuthorizationManager authorizations,
        SecurityAuditLogger audit)
    {
        if (!currentUser.HasPermission(IdentityPermissions.RolesManage) && await GrantsIdentityPermissionsAsync(roles, request.Role))
            return TypedResults.Forbid();

        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
            return UserNotFound();

        if (!await roles.RoleExistsAsync(request.Role))
            return TypedResults.NotFound(new MessageResponse("Role not found."));

        if (!await users.IsInRoleAsync(user, request.Role))
        {
            var result = await users.AddToRoleAsync(user, request.Role);
            if (!result.Succeeded)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["role"] = result.Errors.Select(error => error.Description).ToArray()
                });
            }

            await RoleChangedAsync(user, cache, tokens, authorizations);
            audit.RoleAssigned(user.Id, request.Role, currentUser.UserId);
        }

        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound<MessageResponse>, Conflict<MessageResponse>, ForbidHttpResult>> RemoveRole(
        Guid userId,
        string role,
        UserManager<ApplicationUser> users,
        RoleManager<ApplicationRole> roles,
        IdentityServerDbContext store,
        ICurrentUser currentUser,
        HybridCache cache,
        IOpenIddictTokenManager tokens,
        IOpenIddictAuthorizationManager authorizations,
        SecurityAuditLogger audit,
        CancellationToken cancellationToken)
    {
        if (!currentUser.HasPermission(IdentityPermissions.RolesManage) && await GrantsIdentityPermissionsAsync(roles, role))
            return TypedResults.Forbid();

        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
            return UserNotFound();

        if (await users.IsInRoleAsync(user, role))
        {
            // Refused, the role is still there: nothing else of the change may happen.
            var refusal = IsAdministrator(roles, role)
                ? await RemoveAdministratorAsync(user, users, store, roles.NormalizeKey(role), cancellationToken)
                : await RemoveFromRoleAsync(user, role, users);
            if (refusal is not null)
                return TypedResults.Conflict(new MessageResponse(refusal));

            await RoleChangedAsync(user, cache, tokens, authorizations);
            audit.RoleRemoved(user.Id, role, currentUser.UserId);
        }

        return TypedResults.NoContent();
    }

    // Why the role wasn't removed, or null when it was: the save lost to a concurrent write of the account.
    private static async Task<string?> RemoveFromRoleAsync(ApplicationUser user, string role, UserManager<ApplicationUser> users) =>
        (await users.RemoveFromRoleAsync(user, role)).Succeeded
            ? null
            : "The account was changed by another request, so the role wasn't removed. Try again.";

    // Without an administrator nobody could grant the role again, short of editing the database. Only a member with
    // two-factor authentication has the role in effect (IdentityPermissionResolver), so one of them must remain. The check
    // and the removal are one transaction that first locks the role's row, by an update that changes nothing: of two
    // administrators removed at once, the second waits and then sees the first one gone.
    private static async Task<string?> RemoveAdministratorAsync(
        ApplicationUser user, UserManager<ApplicationUser> users, IdentityServerDbContext store, string? roleName, CancellationToken cancellationToken)
    {
        // A transaction of our own runs inside the execution strategy. Its replay ends in a refusal, like the invitation's
        // (docs/plan/RESEARCH.md R-139).
        var strategy = store.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            // Disposed without a commit, it rolls back.
            await using var transaction = await store.Database.BeginTransactionAsync(cancellationToken);

            await store.Roles.Where(role => role.NormalizedName == roleName)
                .ExecuteUpdateAsync(set => set.SetProperty(role => role.ConcurrencyStamp, role => role.ConcurrencyStamp), cancellationToken);
            var anotherRemains = await store.UserRoles.AnyAsync(member => member.UserId != user.Id
                && store.Roles.Any(role => role.Id == member.RoleId && role.NormalizedName == roleName)
                && store.Users.Any(account => account.Id == member.UserId && account.TwoFactorEnabled), cancellationToken);
            if (!anotherRemains)
                return "The last administrator keeps the role.";

            var refusal = await RemoveFromRoleAsync(user, IdentityRoles.Administrator, users);
            if (refusal is null)
                await transaction.CommitAsync(cancellationToken);
            return refusal;
        });
    }

    // A role that grants any of the identity provider's own permissions is identity:roles:manage's to hand out or take
    // away, not identity:users:manage's: its holder could otherwise give themselves such a role (one with
    // identity:roles:manage, say) and from there any role, Administrator included. The Administrator role holds every
    // permission without storing them (IdentityPermissionResolver), so it is recognized by its name; any other role by
    // its permission claims. An unknown role grants nothing here and is answered as such later.
    private static async Task<bool> GrantsIdentityPermissionsAsync(RoleManager<ApplicationRole> roles, string role)
    {
        if (IsAdministrator(roles, role))
            return true;

        var stored = await roles.FindByNameAsync(role);
        return stored is not null && (await roles.GetClaimsAsync(stored)).Any(claim =>
            string.Equals(claim.Type, NovaClaims.Permission, StringComparison.Ordinal)
            && claim.Value.StartsWith(IdentityPermissions.Prefix, StringComparison.Ordinal));
    }

    // Role names are compared the way the store finds them (normalized), so "administrator" is the same role.
    private static bool IsAdministrator(RoleManager<ApplicationRole> roles, string role) =>
        string.Equals(roles.NormalizeKey(role), roles.NormalizeKey(IdentityRoles.Administrator), StringComparison.Ordinal);

    // The user's permissions are resolved again on their next request, not when the cached ones expire; the refresh
    // tokens and authorizations issued under the old roles end (the access tokens run out within 15 minutes). The role is
    // saved by then, so a client that leaves doesn't stop either.
    private static async Task RoleChangedAsync(
        ApplicationUser user,
        HybridCache cache,
        IOpenIddictTokenManager tokens,
        IOpenIddictAuthorizationManager authorizations)
    {
        await cache.RemovePermissionsAsync(user.Id.ToString(), CancellationToken.None);
        await AccountEndpoints.RevokeSessionsAsync(user, tokens, authorizations);
    }

    private static NotFound<MessageResponse> UserNotFound() =>
        TypedResults.NotFound(new MessageResponse("User not found."));
}
