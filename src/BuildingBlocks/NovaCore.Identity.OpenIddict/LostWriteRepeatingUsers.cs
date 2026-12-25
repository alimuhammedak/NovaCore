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
/// After a repeat that succeeds the caller's account has the stored values, so the caller can go on with it: make a token
/// of its security stamp, save another change. A property the caller changed on it without saving isn't part of the
/// repeat, and is back at its stored value.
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
    IServiceScopeFactory scopes,
    IdentityServerDbContext context)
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
    /// Renews the security stamp, which ends the provider's sign-in cookies.
    /// </summary>
    public override async Task<IdentityResult> UpdateSecurityStampAsync(ApplicationUser user) =>
        await RepeatIfLostAsync(user, await RenewStampOnceAsync(user), static (users, account) => users.RenewStampOnceAsync(account));

    /// <summary>
    /// Counts a wrong password or code toward lockout, so guesses that overlap lock the account after as many as guesses
    /// in turn. Here rather than at the callers: <see cref="SignInManager{TUser}"/> counts through this method too, and asks
    /// next whether <paramref name="user"/> is locked, as every caller does.
    /// </summary>
    public override async Task<IdentityResult> AccessFailedAsync(ApplicationUser user) =>
        await RepeatIfLostAsync(user, await CountFailureOnceAsync(user), static async (users, account) =>
            // Locked by the other requests' guesses meanwhile: like a guess on a locked account, it starts no new count.
            await users.IsLockedOutAsync(account) ? IdentityResult.Success : await users.CountFailureOnceAsync(account));

    /// <summary>
    /// Gives the account a role. A role the other request gave meanwhile is enough.
    /// </summary>
    public override async Task<IdentityResult> AddToRoleAsync(ApplicationUser user, string role) =>
        await RepeatIfLostAsync(user, await AddToRoleOnceAsync(user, role), async (users, account) =>
            await users.IsInRoleAsync(account, role) ? IdentityResult.Success : await users.AddToRoleOnceAsync(account, role));

    /// <summary>
    /// Removes the password of an account whose address nobody has confirmed (a repeated registration). A removal lost to
    /// another write (a wrong guess that counts) would leave the password behind the confirmation link already sent. An
    /// account confirmed meanwhile keeps its password: that is a success, and <paramref name="user"/> then says confirmed.
    /// </summary>
    public async Task<IdentityResult> RemoveUnprovenPasswordAsync(ApplicationUser user) =>
        await RepeatIfLostAsync(user, await RemovePasswordAsync(user), static async (users, account) =>
            account.EmailConfirmed || !await users.HasPasswordAsync(account)
                ? IdentityResult.Success
                : await users.RemovePasswordAsync(account));

    private Task<IdentityResult> AddToRoleOnceAsync(ApplicationUser user, string role) => base.AddToRoleAsync(user, role);

    private Task<IdentityResult> CountFailureOnceAsync(ApplicationUser user) => base.AccessFailedAsync(user);

    private Task<IdentityResult> RenewStampOnceAsync(ApplicationUser user) => base.UpdateSecurityStampAsync(user);

    // Every repeat reads the account in a new scope: the context of the lost save still holds its changes and the old
    // stamp, so nothing more can be saved through it until the account is read again. Nor would a token made from its
    // unsaved security stamp ever be accepted.
    private async Task<IdentityResult> RepeatIfLostAsync(
        ApplicationUser user, IdentityResult result, Func<LostWriteRepeatingUsers, ApplicationUser, Task<IdentityResult>> write)
    {
        if (!IsLost(result))
            return result;

        for (var repeat = 0; repeat < MaxRepeats && IsLost(result); repeat++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var users = (LostWriteRepeatingUsers)scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            if (await users.FindByIdAsync(user.Id.ToString()) is not { } account)
                return result;

            result = await write(users, account);
        }

        // Also tracks the account again that a lost role save left detached (HashedRecoveryCodesUserStore).
        if (result.Succeeded)
            await context.Entry(user).ReloadAsync(CancellationToken);
        return result;
    }

    private static bool IsLost(IdentityResult result) =>
        result.Errors.Any(error => string.Equals(error.Code, nameof(IdentityErrorDescriber.ConcurrencyFailure), StringComparison.Ordinal));
}
