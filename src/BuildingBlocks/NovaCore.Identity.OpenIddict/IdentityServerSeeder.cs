using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NovaCore.AspNetCore.Authorization;
using NovaCore.AspNetCore.Identity;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NovaCore.Identity.OpenIddict;

/// <summary>
/// When <c>Identity:Seed:SeedOnStartup</c> is true, seeds the store on startup. Idempotent:
/// <list type="bullet">
///   <item>the Administrator role gets every permission the modules declare, the User role the ones
///   <c>Identity:Seed:UserPermissions</c> lists (least privilege: a list the host chose, not a naming rule);</item>
///   <item>the initial administrator is created when <c>Identity:Seed:AdminEmail</c> and <c>AdminPassword</c> are set
///   (the role counts once they turn two-factor authentication on);</item>
///   <item>the configured clients are created or updated to match; clients no longer configured are left alone.</item>
/// </list>
/// </summary>
/// <remarks>
/// Instances that start together on an empty store seed it at once. The one whose save loses reads the store again and goes
/// on with what the other wrote, instead of failing to start.
/// </remarks>
internal sealed partial class IdentityServerSeeder(
    IServiceProvider serviceProvider,
    IEnumerable<IPermissionDefinitionProvider> permissionProviders,
    IOptions<IdentityServerOptions> options,
    TimeProvider timeProvider,
    ILogger<IdentityServerSeeder> logger) : IHostedService
{
    /// <summary>
    /// How often a seed is tried. A lost save means another instance is ahead, so the next try finds more of it done; a save
    /// that fails for another reason fails every try, and the last one stops the host.
    /// </summary>
    private const int MaxTries = 5;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Seed.SeedOnStartup)
            return;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // A scope per try: the context of a lost save still holds its changes.
                await using var scope = serviceProvider.CreateAsyncScope();
                await SeedAsync(scope.ServiceProvider, cancellationToken);
                return;
            }
            catch (Exception exception) when (attempt < MaxTries
                && exception is DbUpdateException or OpenIddictExceptions.ConcurrencyException or OpenIddictExceptions.ValidationException)
            {
                LogSeedRepeated(exception, attempt);
            }
        }
    }

    private async Task SeedAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<IdentityServerDbContext>();
        var roles = services.GetRequiredService<RoleManager<ApplicationRole>>();
        await SeedRolesAsync(roles, store);
        await SeedAdministratorAsync(services.GetRequiredService<UserManager<ApplicationUser>>(), roles, store);

        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();

        foreach (var client in options.Value.Clients)
        {
            var descriptor = Describe(client);
            var application = await applications.FindByClientIdAsync(client.ClientId, cancellationToken);

            if (application is null)
            {
                await applications.CreateAsync(descriptor, cancellationToken);
                LogClientCreated(client.ClientId);
            }
            else if (await IsUpToDateAsync(applications, application, descriptor, cancellationToken))
            {
                LogClientUnchanged(client.ClientId);
            }
            else
            {
                await applications.UpdateAsync(application, descriptor, cancellationToken);
                LogClientUpdated(client.ClientId);
            }
        }
    }

    // UpdateAsync(application, descriptor) hashes the secret again whenever the descriptor's differs from the stored one,
    // and the descriptor holds the configured plain secret, the store its hash: every start would hash every confidential
    // client's secret anew and write the row, and two instances starting together would race on its concurrency token.
    // So a configured secret that still validates against the stored hash is replaced by that hash (UpdateAsync then
    // keeps it), and a client whose stored fields all match is not written at all. A rotated secret doesn't validate and
    // is hashed and written as before (docs/plan/RESEARCH.md R-142).
    private static async Task<bool> IsUpToDateAsync(
        IOpenIddictApplicationManager applications, object application, OpenIddictApplicationDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        // Validation first: a hash OpenIddict finds too weak is rehashed and stored by the validation itself, and the
        // comparison below must see that hash.
        var secretUnchanged = !string.IsNullOrEmpty(descriptor.ClientSecret)
            && await applications.HasClientTypeAsync(application, ClientTypes.Confidential, cancellationToken)
            && await applications.ValidateClientSecretAsync(application, descriptor.ClientSecret, cancellationToken);

        var stored = new OpenIddictApplicationDescriptor();
        await applications.PopulateAsync(stored, application, cancellationToken);

        if (secretUnchanged)
            descriptor.ClientSecret = stored.ClientSecret;

        return Matches(stored, descriptor);
    }

    // Every field of the descriptor, as UpdateAsync would write it.
    private static bool Matches(OpenIddictApplicationDescriptor stored, OpenIddictApplicationDescriptor wanted) =>
        string.Equals(stored.ApplicationType, wanted.ApplicationType, StringComparison.Ordinal)
        && string.Equals(stored.ClientId, wanted.ClientId, StringComparison.Ordinal)
        && string.Equals(stored.ClientSecret, wanted.ClientSecret, StringComparison.Ordinal)
        && string.Equals(stored.ClientType, wanted.ClientType, StringComparison.Ordinal)
        && string.Equals(stored.ConsentType, wanted.ConsentType, StringComparison.Ordinal)
        && string.Equals(stored.DisplayName, wanted.DisplayName, StringComparison.Ordinal)
        && SameEntries(stored.DisplayNames, wanted.DisplayNames, string.Equals)
        && (stored.JsonWebKeySet, wanted.JsonWebKeySet) is (null, null)
        && stored.Permissions.SetEquals(wanted.Permissions)
        && SameAddresses(stored.PostLogoutRedirectUris, wanted.PostLogoutRedirectUris)
        && SameAddresses(stored.RedirectUris, wanted.RedirectUris)
        && stored.Requirements.SetEquals(wanted.Requirements)
        && SameEntries(stored.Properties, wanted.Properties, JsonElement.DeepEquals)
        && SameEntries(stored.Settings, wanted.Settings, string.Equals);

    private static bool SameEntries<TKey, TValue>(
        Dictionary<TKey, TValue> stored, Dictionary<TKey, TValue> wanted, Func<TValue, TValue, bool> equal)
        where TKey : notnull =>
        stored.Count == wanted.Count
        && stored.All(entry => wanted.TryGetValue(entry.Key, out var value) && equal(entry.Value, value));

    // OpenIddict stores an address's text and compares a request's redirect_uri with it ordinally; Uri equality calls
    // https://a/cb and https://a:443/cb the same, so it would keep a stored spelling the clients no longer send.
    private static bool SameAddresses(HashSet<Uri> stored, HashSet<Uri> wanted) =>
        stored.Select(uri => uri.OriginalString).ToHashSet(StringComparer.Ordinal)
            .SetEquals(wanted.Select(uri => uri.OriginalString));

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task SeedRolesAsync(RoleManager<ApplicationRole> roles, IdentityServerDbContext store)
    {
        var permissions = permissionProviders
            .SelectMany(provider => provider.GetPermissions())
            .DistinctBy(permission => permission.Name, StringComparer.Ordinal)
            .ToList();

        await EnsureRoleAsync(roles, store, IdentityRoles.Administrator, "Full administrative access",
            permissions.Select(permission => permission.Name));

        await EnsureRoleAsync(roles, store, IdentityRoles.User, "Standard authenticated user", options.Value.Seed.UserPermissions);
    }

    // Adds missing permissions to the role; never removes one an administrator granted.
    private async Task EnsureRoleAsync(
        RoleManager<ApplicationRole> roles, IdentityServerDbContext store, string name, string description, IEnumerable<string> permissions)
    {
        var role = await roles.FindByNameAsync(name);
        if (role is null)
        {
            // Saved with its permissions: another instance that finds the role a moment later would add them a second time.
            role = new ApplicationRole(name) { Description = description };
            store.RoleClaims.AddRange(permissions.Select(permission =>
                new IdentityRoleClaim<Guid> { RoleId = role.Id, ClaimType = NovaClaims.Permission, ClaimValue = permission }));
            var created = await roles.CreateAsync(role);
            if (!created.Succeeded)
            {
                store.ChangeTracker.Clear();
                // Another instance created it between the lookup and the validation.
                if (await roles.FindByNameAsync(name) is null)
                    LogRoleNotCreated(name, string.Join(", ", created.Errors.Select(error => error.Description)));
            }

            return;
        }

        var existing = (await roles.GetClaimsAsync(role))
            .Where(claim => string.Equals(claim.Type, NovaClaims.Permission, StringComparison.Ordinal))
            .Select(claim => claim.Value)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var permission in permissions)
            if (existing.Add(permission))
                await roles.AddClaimAsync(role, new Claim(NovaClaims.Permission, permission));
    }

    private async Task SeedAdministratorAsync(
        UserManager<ApplicationUser> users, RoleManager<ApplicationRole> roles, IdentityServerDbContext store)
    {
        var seed = options.Value.Seed;
        if (string.IsNullOrWhiteSpace(seed.AdminEmail) || string.IsNullOrWhiteSpace(seed.AdminPassword))
        {
            LogAdministratorSkipped();
            return;
        }

        // An account that already has the address stays as it is, without the role: anyone may have registered it.
        if (await users.FindByEmailAsync(seed.AdminEmail) is not null)
            return;

        // An account without the role would stay without it, since the next start finds the address in use.
        if (!await roles.RoleExistsAsync(IdentityRoles.Administrator))
        {
            LogAdministratorNotCreated($"there is no role {IdentityRoles.Administrator}");
            return;
        }

        var administrator = new ApplicationUser
        {
            UserName = seed.AdminEmail,
            Email = seed.AdminEmail,
            EmailConfirmed = true,
            DisplayName = "Administrator",
            CreatedAtUtc = timeProvider.GetUtcNow()
        };
        var created = await users.CreateInRoleAsync(store, administrator, seed.AdminPassword, IdentityRoles.Administrator);
        if (created.Succeeded)
        {
            LogAdministratorCreated(seed.AdminEmail);
            return;
        }

        // Another instance created the account since the lookup above.
        if (await users.FindByEmailAsync(seed.AdminEmail) is null)
            LogAdministratorNotCreated(string.Join(", ", created.Errors.Select(error => error.Description)));
    }

    private static OpenIddictApplicationDescriptor Describe(IdentityClientOptions client)
    {
        var confidential = !string.IsNullOrEmpty(client.ClientSecret);
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = client.ClientId,
            ClientSecret = confidential ? client.ClientSecret : null,
            ClientType = confidential ? ClientTypes.Confidential : ClientTypes.Public,
            DisplayName = client.DisplayName,
            // First-party clients, configured by the host: no consent screen.
            ConsentType = ConsentTypes.Implicit
        };

        if (client.SignsInUsers)
        {
            descriptor.Permissions.UnionWith(
            [
                Permissions.Endpoints.Authorization,
                Permissions.Endpoints.Token,
                Permissions.Endpoints.Revocation,
                Permissions.Endpoints.EndSession,
                Permissions.GrantTypes.AuthorizationCode,
                Permissions.GrantTypes.RefreshToken,
                Permissions.ResponseTypes.Code,
                Permissions.Scopes.Profile,
                Permissions.Scopes.Email,
                Permissions.Scopes.Roles
            ]);
            descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
            descriptor.RedirectUris.UnionWith(client.RedirectUris);
            descriptor.PostLogoutRedirectUris.UnionWith(client.PostLogoutRedirectUris);
        }
        else
        {
            descriptor.Permissions.UnionWith([Permissions.Endpoints.Token, Permissions.GrantTypes.ClientCredentials]);
        }

        return descriptor;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Identity seed: created client {ClientId}.")]
    private partial void LogClientCreated(string clientId);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Identity seed: updated client {ClientId}.")]
    private partial void LogClientUpdated(string clientId);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Identity seed: could not create role {Role}: {Errors}")]
    private partial void LogRoleNotCreated(string role, string errors);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Identity seed: Identity:Seed:AdminEmail/AdminPassword not set, so no administrator is created.")]
    private partial void LogAdministratorSkipped();

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Identity seed: could not create the administrator: {Errors}")]
    private partial void LogAdministratorNotCreated(string errors);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "Identity seed: created the administrator {Email}.")]
    private partial void LogAdministratorCreated(string email);

    [LoggerMessage(EventId = 7, Level = LogLevel.Debug, Message = "Identity seed: client {ClientId} is up to date.")]
    private partial void LogClientUnchanged(string clientId);

    [LoggerMessage(EventId = 49, Level = LogLevel.Warning, Message = "Identity seed: try {Attempt} failed to save, maybe to another instance that seeds at the same time; trying again.")]
    private partial void LogSeedRepeated(Exception exception, int attempt);
}
