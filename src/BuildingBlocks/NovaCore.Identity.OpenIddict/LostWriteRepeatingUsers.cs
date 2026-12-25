using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NovaCore.Identity.OpenIddict;

/// <summary>
/// Identity's <see cref="UserManager{TUser}"/>, repeating a write that lost to a concurrent write of the account when it
/// is right whatever the other request changed. The user store saves the account with its concurrency stamp, so of two
/// requests that read it before either wrote, the second gets <see cref="IdentityErrorDescriber.ConcurrencyFailure"/> and
/// changes nothing. Every other lost write stays a failure, and its caller refuses the request.
/// It also answers for an address the database can't be asked about (<see cref="FindByEmailAsync"/>).
/// </summary>
internal sealed class LostWriteRepeatingUsers(
    IUserStore<ApplicationUser> store,
    IOptions<IdentityOptions> options,
    IPasswordHasher<ApplicationUser> hasher,
    IEnumerable<IUserValidator<ApplicationUser>> userValidators,
    IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
    ILookupNormalizer normalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<ApplicationUser>> logger,
    IServiceScopeFactory scopes)
    : UserManager<ApplicationUser>(store, options, hasher, userValidators, passwordValidators, normalizer, errors, services, logger)
{
    /// <summary>
    /// How often a lost write is repeated. Each loss means another request's write went through, so an ordinary overlap
    /// needs one or two. Not below <see cref="LockoutOptions.MaxFailedAccessAttempts"/> (5): a wrong guess that loses that
    /// often to other wrong guesses finds the account locked by them.
    /// </summary>
    internal const int MaxRepeats = 5;

    /// <summary>
    /// The account of <paramref name="email"/>. No address holds a NUL (Identity's user name rule), and PostgreSQL refuses one
    /// in a parameter, so it isn't looked up: every endpoint that takes an address answers it like an unknown one.
    /// </summary>
    public override async Task<ApplicationUser?> FindByEmailAsync(string email) =>
        email?.Contains('\0', StringComparison.Ordinal) == true ? null : await base.FindByEmailAsync(email!);

    /// <summary>
    /// Renews the security stamp, which ends the provider's sign-in cookies. After a repeat <paramref name="user"/> is
    /// still the account as this request read it.
    /// </summary>
    public override async Task<IdentityResult> UpdateSecurityStampAsync(ApplicationUser user) =>
        await RepeatIfLostAsync(user, await RenewStampOnceAsync(user), static (users, account) => users.RenewStampOnceAsync(account));

    /// <summary>
    /// Counts a wrong password or code toward lockout, so guesses that overlap lock the account after as many as guesses
    /// in turn. Here rather than at the callers: <see cref="SignInManager{TUser}"/> counts through this method too. After a
    /// repeat <paramref name="user"/> has the stored count and lockout, since callers ask next whether it is locked.
    /// </summary>
    public override async Task<IdentityResult> AccessFailedAsync(ApplicationUser user) =>
        await RepeatIfLostAsync(user, await CountFailureOnceAsync(user), async (users, account) =>
        {
            // Locked by the other requests' guesses meanwhile: like a guess on a locked account, it starts no new count.
            var result = await users.IsLockedOutAsync(account) ? IdentityResult.Success : await users.CountFailureOnceAsync(account);
            user.AccessFailedCount = account.AccessFailedCount;
            user.LockoutEnd = account.LockoutEnd;
            return result;
        });

    /// <summary>
    /// Gives the account a role. Nobody repeats it for an account created a moment before (registration, an invitation), so
    /// a lost one would leave the account without the role for good. A role the other request gave meanwhile is enough.
    /// </summary>
    public override async Task<IdentityResult> AddToRoleAsync(ApplicationUser user, string role) =>
        await RepeatIfLostAsync(user, await AddToRoleOnceAsync(user, role), async (users, account) =>
            await users.IsInRoleAsync(account, role) ? IdentityResult.Success : await users.AddToRoleOnceAsync(account, role));

    private Task<IdentityResult> AddToRoleOnceAsync(ApplicationUser user, string role) => base.AddToRoleAsync(user, role);

    private Task<IdentityResult> CountFailureOnceAsync(ApplicationUser user) => base.AccessFailedAsync(user);

    private Task<IdentityResult> RenewStampOnceAsync(ApplicationUser user) => base.UpdateSecurityStampAsync(user);

    // Every repeat reads the account in a new scope: the context of the lost save still holds its changes and the old
    // stamp, so nothing more can be saved through it.
    private async Task<IdentityResult> RepeatIfLostAsync(
        ApplicationUser user, IdentityResult result, Func<LostWriteRepeatingUsers, ApplicationUser, Task<IdentityResult>> write)
    {
        for (var repeat = 0; repeat < MaxRepeats && IsLost(result); repeat++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var users = (LostWriteRepeatingUsers)scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            if (await users.FindByIdAsync(user.Id.ToString()) is not { } account)
                return result;

            result = await write(users, account);
        }

        return result;
    }

    private static bool IsLost(IdentityResult result) =>
        result.Errors.Any(error => string.Equals(error.Code, nameof(IdentityErrorDescriber.ConcurrencyFailure), StringComparison.Ordinal));
}
