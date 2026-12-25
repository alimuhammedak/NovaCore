using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NovaCore.Identity.OpenIddict;
using Xunit;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// The seeded administrator and their role are one change: a start that can't give the role leaves no account, so the
/// next start seeds both. An account that already uses the address is left as it is, since anyone may have registered it.
/// </summary>
[Collection(IdentityServerTestGroup.Name)]
public sealed class AdministratorSeedTests
{
    private const string Created = "Identity seed: created the administrator";

    [Fact]
    public async Task An_administrator_whose_role_was_not_saved_is_seeded_again_at_the_next_start()
    {
        // The account's own save is the first validation, the role's the second.
        var validator = new RefusingUserValidator(refusedCall: 2);
        using var log = new LogCapture();
        await using var host = await StartAsync(log, builder => builder.Services.AddSingleton<IUserValidator<ApplicationUser>>(validator));

        Assert.Null(await AdministratorRolesAsync(host));
        Assert.DoesNotContain(log.Messages, message => message.StartsWith(Created, StringComparison.Ordinal));
        Assert.Single(log.Messages, message => message.StartsWith("Identity seed: could not create the administrator", StringComparison.Ordinal));

        await SeedAgainAsync(host);

        Assert.Equal(["Administrator"], await AdministratorRolesAsync(host));
        Assert.Single(log.Messages, message => message.StartsWith(Created, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_existing_account_with_the_administrators_address_gets_no_role()
    {
        using var log = new LogCapture();
        await using var host = await StartAsync(log);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.DeleteAsync((await users.FindByEmailAsync(AdminTests.AdminEmail))!)).Succeeded);
        }

        await host.CreateUserAsync(AdminTests.AdminEmail, "a long passphrase for tests");

        await SeedAgainAsync(host);

        Assert.Equal([], await AdministratorRolesAsync(host));
    }

    // A product's code names the roles by these constants, so they must be the seeded roles' names.
    [Fact]
    public async Task The_public_role_names_are_the_seeded_roles()
    {
        await using var host = await IdentityServerTestHost.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();

        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>().Roles.Select(role => role.Name).ToList();

        // This assembly sees the add-on's internals, so using them here proves nothing about a product.
        Assert.True(typeof(IdentityRoles).IsPublic);
        Assert.Equal([IdentityRoles.Administrator, IdentityRoles.User], roles.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    private static Task<IdentityServerTestHost> StartAsync(LogCapture log, Action<WebApplicationBuilder>? configure = null) =>
        IdentityServerTestHost.StartAsync(configure: builder =>
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Identity:Seed:AdminEmail"] = AdminTests.AdminEmail,
                ["Identity:Seed:AdminPassword"] = AdminTests.AdminPassword
            });
            builder.Logging.AddProvider(log);
            configure?.Invoke(builder);
        });

    // What the next start of the host does with the store it finds.
    private static Task SeedAgainAsync(IdentityServerTestHost host) =>
        host.Services.GetServices<IHostedService>()
            .Single(service => string.Equals(service.GetType().Name, "IdentityServerSeeder", StringComparison.Ordinal))
            .StartAsync(TestContext.Current.CancellationToken);

    private static async Task<IList<string>?> AdministratorRolesAsync(IdentityServerTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.FindByEmailAsync(AdminTests.AdminEmail) is { } administrator ? await users.GetRolesAsync(administrator) : null;
    }

    private sealed class RefusingUserValidator(int refusedCall) : IUserValidator<ApplicationUser>
    {
        private int _calls;

        public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user) =>
            Task.FromResult(Interlocked.Increment(ref _calls) == refusedCall
                ? IdentityResult.Failed(new IdentityError { Code = "Refused", Description = "Refused by the test." })
                : IdentityResult.Success);
    }
}
