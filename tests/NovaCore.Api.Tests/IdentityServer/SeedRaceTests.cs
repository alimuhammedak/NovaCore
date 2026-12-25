using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NovaCore.AspNetCore.Authorization;
using NovaCore.Identity.OpenIddict;
using OpenIddict.EntityFrameworkCore.Models;
using Xunit;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// Two instances of a host that start together on an empty store seed it once: the one whose save loses to the other's
/// takes what it finds instead of failing to start (G-35).
/// </summary>
[Collection(IdentityServerTestGroup.Name)]
public sealed class SeedRaceTests
{
    [Theory]
    [InlineData(typeof(ApplicationRole))]
    [InlineData(typeof(ApplicationUser))]
    [InlineData(typeof(OpenIddictEntityFrameworkCoreApplication))]
    public async Task Two_instances_that_seed_at_once_seed_once(Type lost)
    {
        var race = new BeforeSaveRace(entry => entry.State == EntityState.Added && entry.Metadata.ClrType == lost);
        using var log = new LogCapture();
        await using var host = await StartAsync(race, log);
        await EmptyAsync(host);

        var competed = false;
        race.Arm(async () =>
        {
            competed = true;
            await SeedAsync(host);
        });
        await SeedAsync(host);

        Assert.True(competed);
        Assert.DoesNotContain(log.Messages, message => message.Contains("could not create", StringComparison.Ordinal));
        await AssertSeededOnceAsync(host);
    }

    private static Task<IdentityServerTestHost> StartAsync(BeforeSaveRace race, LogCapture log) =>
        IdentityServerTestHost.StartAsync(configure: builder =>
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Identity:Seed:AdminEmail"] = AdminTests.AdminEmail,
                ["Identity:Seed:AdminPassword"] = AdminTests.AdminPassword,
                ["Identity:Seed:UserPermissions:0"] = IdentityServerTestHost.ProbePermission
            });
            builder.Services.AddPermissionDefinitions<AdminTests.ProbePermissions>();
            builder.Logging.AddProvider(log);
            builder.Services.ConfigureDbContext<IdentityServerDbContext>(options => options.AddInterceptors(race));
        });

    private static async Task AssertSeededOnceAsync(IdentityServerTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IdentityServerDbContext>();
        var roles = await store.Roles.Select(role => role.Name!).ToListAsync(Cancellation);
        Assert.Equal(["Administrator", "User"], roles.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        var permissions = await store.RoleClaims
            .Where(claim => store.Roles.Any(role => role.Id == claim.RoleId && role.Name == "User"))
            .Select(claim => claim.ClaimValue!)
            .ToListAsync(Cancellation);
        Assert.Equal([IdentityServerTestHost.ProbePermission], permissions, StringComparer.Ordinal);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var administrator = Assert.Single(await store.Users.ToListAsync(Cancellation));
        Assert.Equal(["Administrator"], await users.GetRolesAsync(administrator), StringComparer.Ordinal);
        Assert.Equal(1, await store.Set<OpenIddictEntityFrameworkCoreApplication>().CountAsync(Cancellation));
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task EmptyAsync(IdentityServerTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IdentityServerDbContext>();
        await store.Users.ExecuteDeleteAsync(Cancellation);
        await store.Roles.ExecuteDeleteAsync(Cancellation);
        await store.Set<OpenIddictEntityFrameworkCoreApplication>().ExecuteDeleteAsync(Cancellation);
    }

    // What an instance's start does with the store it finds.
    private static Task SeedAsync(IdentityServerTestHost host) =>
        host.Services.GetServices<IHostedService>()
            .Single(service => string.Equals(service.GetType().Name, "IdentityServerSeeder", StringComparison.Ordinal))
            .StartAsync(Cancellation);
}
