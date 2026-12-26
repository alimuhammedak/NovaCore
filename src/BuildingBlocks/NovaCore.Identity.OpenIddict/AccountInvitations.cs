using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NovaCore.Abstractions.Identity;
using NovaCore.Abstractions.Results;
using NovaCore.AspNetCore.Auth;

namespace NovaCore.Identity.OpenIddict;

/// <summary>
/// Invites a person to an account: the provider emails a link that sets the password and confirms the address. The
/// invitation is the account's only; a product that invites someone into a tenant adds the membership itself with the
/// returned subject (e.g. <c>TenantDirectory.AddMemberAsync(tenant, subject, roles)</c>), so the identity and
/// multi-tenancy add-ons don't know each other. <see cref="CreateAccountAsync"/> opens the account alone, for a product that
/// prepares it before it invites. Guard the endpoint that calls either with the product's own permission.
/// </summary>
/// <remarks>
/// A new address gets an account without a password that can't sign in until the invitation is accepted. An existing
/// account isn't changed: accepting the invitation of a confirmed account sets no password (the person signs in with
/// their own), so an invitation can't take over an account. The link works once, for <see cref="Lifetime"/>, and holds a
/// 256-bit random token the store keeps only as its SHA-256 hash. The email is queued, never awaited.
/// </remarks>
public sealed class AccountInvitations
{
    /// <summary>How long an invitation link works.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private static readonly Error InvalidEmail =
        Error.Validation("invitation.invalid_email", "The address can't be an account's user name.");

    private static readonly Error AddressTaken =
        Error.Conflict("invitation.address_taken", "Another account holds the address as its user name.");

    private static readonly Error InvalidDisplayName = Error.Validation(
        "invitation.invalid_display_name", $"The display name is longer than {ApplicationUser.MaxDisplayNameLength} characters or holds a NUL character.");

    // The multi-tenancy add-on's limit of a tenant's name; the add-ons don't know each other.
    private const int MaxTenantNameLength = 200;

    private static readonly Error InvalidTenantName = Error.Validation(
        "invitation.invalid_tenant_name", $"The tenant's name is longer than {MaxTenantNameLength} characters or holds a control character.");

    private readonly UserManager<ApplicationUser> _users;
    private readonly IdentityServerDbContext _store;
    private readonly EmailQueue _emails;
    private readonly JwtOptions _jwt;
    private readonly IdentitySignInOptions _signIn;
    private readonly TimeProvider _timeProvider;
    private readonly SecurityAuditLogger _audit;
    private readonly ICurrentUser _currentUser;

    internal AccountInvitations(
        UserManager<ApplicationUser> users,
        IdentityServerDbContext store,
        EmailQueue emails,
        IOptions<JwtOptions> jwt,
        IOptions<IdentityServerOptions> identity,
        TimeProvider timeProvider,
        SecurityAuditLogger audit,
        ICurrentUser currentUser)
    {
        _users = users;
        _store = store;
        _emails = emails;
        _jwt = jwt.Value;
        _signIn = identity.Value.SignIn;
        _timeProvider = timeProvider;
        _audit = audit;
        _currentUser = currentUser;
    }

    /// <summary>
    /// Emails an invitation to <paramref name="email"/>, creating the account when the address has none, and returns the
    /// account's id, the <c>sub</c> of its tokens. The security audit log records the invitation with the signed-in
    /// caller's id as the inviter (none outside a request).
    /// </summary>
    /// <param name="email">The invited person's email address.</param>
    /// <param name="cancellationToken">Cancels saving the invitation.</param>
    /// <returns>
    /// The invited account's id; or <c>invitation.invalid_email</c> (validation) when the address can't be an account's
    /// user name (Identity's <c>AllowedUserNameCharacters</c>), or <c>invitation.address_taken</c> (conflict) when another
    /// account holds it as its user name. Two invitations racing to create one account both invite the one created.
    /// </returns>
    public Task<Result<Guid>> InviteAsync(string email, CancellationToken cancellationToken) =>
        InviteAsync(email, tenantName: null, cancellationToken);

    /// <summary>
    /// Invites as <see cref="InviteAsync(string, CancellationToken)"/> does, and names in the email the tenant the person is
    /// invited to (<see cref="AccountEmail.TenantName"/>). Only the email carries the name: it isn't stored, and the
    /// invitation gives no access to the tenant.
    /// </summary>
    /// <param name="email">The invited person's email address.</param>
    /// <param name="tenantName">
    /// The tenant's name, at most 200 characters; null or blank for none. Pass the stored name of a tenant the caller may
    /// invite to, not text from the request: the recipient reads it as the provider's word.
    /// </param>
    /// <param name="cancellationToken">Cancels saving the invitation.</param>
    /// <returns>
    /// As <see cref="InviteAsync(string, CancellationToken)"/>; or <c>invitation.invalid_tenant_name</c> (validation), with
    /// nobody invited, when the name is too long or holds a control character (a line break could add a header where a
    /// sender puts the name in the subject).
    /// </returns>
    public async Task<Result<Guid>> InviteAsync(
        string email, string? tenantName = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        tenantName = string.IsNullOrWhiteSpace(tenantName) ? null : tenantName.Trim();
        if (tenantName is not null && (tenantName.Length > MaxTenantNameLength || tenantName.Any(char.IsControl)))
            return Result.Failure<Guid>(InvalidTenantName);

        var account = await FindOrCreateAsync(email, displayName: null);
        if (account.IsFailure)
            return Result.Failure<Guid>(account.Error);

        var user = account.Value.User;

        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var now = _timeProvider.GetUtcNow();
        _store.Invitations.Add(new Invitation
        {
            UserId = user.Id,
            TokenHash = Hash(token),
            CreatedAtUtc = now,
            ExpiresAtUtc = now + Lifetime
        });
        await _store.SaveChangesAsync(cancellationToken);

        var link = QueryHelpers.AddQueryString(
            new Uri(new Uri(_jwt.Authority.TrimEnd('/') + "/"), _signIn.InvitationPath.TrimStart('/')).AbsoluteUri, "token", token);
        // Queued, not sent here, like every email of the provider (EmailQueue).
        _emails.Enqueue(new AccountEmail
        {
            Kind = AccountEmailKind.Invitation,
            ToEmail = user.Email!,
            Subject = "You're invited",
            HtmlBody = $"You have been invited to {(tenantName is null ? "an account" : HtmlEncoder.Default.Encode(tenantName))}. <a href=\"{HtmlEncoder.Default.Encode(link)}\">Accept the invitation</a>. "
                + $"The link works once, for {Lifetime.TotalDays:0} days. If you didn't expect it, ignore this email.",
            Link = link,
            TenantName = tenantName
        });
        // The audit names who invited, the signed-in caller of the endpoint that called this (none outside a request).
        _audit.InvitationCreated(user.Id, _currentUser.UserId);
        return Result.Success(user.Id);
    }

    /// <summary>
    /// Creates the account of <paramref name="email"/> without inviting anyone: no invitation, no email. The account has no
    /// password and an unconfirmed address, like an invited one. An address that has an account gets that account's id and
    /// nothing about it changes, its display name included. The security audit log records a created account
    /// (<c>account_created</c>) with the signed-in caller's id (none outside a request), and nothing for an existing one.
    /// </summary>
    /// <remarks>
    /// Nobody signs in to the account until the address's mailbox has set its password. <see cref="InviteAsync(string, CancellationToken)"/> sends the
    /// link for that whenever the product is ready. Until then resending the confirmation and resetting the password send
    /// nothing, but registering the address (while <c>Identity:SignIn:AllowRegistration</c> is on) emails the mailbox a link
    /// that sets the password and confirms the address, as for an invited account: its owner may get in before the
    /// invitation, so give the id only what that person may already use.
    /// <para>
    /// While registration is on, an existing account can also be an unconfirmed one that somebody else registered with a
    /// password of theirs. Accepting an invitation replaces that password, but the confirmation link the registration sent
    /// activates it if the mailbox's owner opens that first; a later invitation then ends in
    /// <c>invitation.account_exists</c>. So with registration on, give the account access only once the invitation is
    /// accepted.
    /// </para>
    /// </remarks>
    /// <param name="email">The person's email address, at most 256 characters.</param>
    /// <param name="displayName">A name to show instead of the address, at most 128 characters like registration's; null for none.</param>
    /// <param name="cancellationToken">Cancels the call before anything is saved.</param>
    /// <returns>
    /// The account's id, the <c>sub</c> of its tokens; or <c>invitation.invalid_display_name</c> (validation) when the name is
    /// too long or holds a NUL character, which PostgreSQL can't store; or, as for <see cref="InviteAsync(string, CancellationToken)"/>, <c>invitation.invalid_email</c> (validation) or
    /// <c>invitation.address_taken</c> (conflict). Two calls racing to create one account both return the one created.
    /// </returns>
    public async Task<Result<Guid>> CreateAccountAsync(string email, string? displayName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        if (displayName is not null
            && (displayName.Length > ApplicationUser.MaxDisplayNameLength || displayName.Contains('\0', StringComparison.Ordinal)))
            return Result.Failure<Guid>(InvalidDisplayName);
        // The user name's column holds no more, so a longer address would fail the insert on a real database.
        if (email.Length > EmailRecipientLimit.MaxAddressLength)
            return Result.Failure<Guid>(InvalidEmail);

        // Identity's managers take no token.
        cancellationToken.ThrowIfCancellationRequested();
        var account = await FindOrCreateAsync(email, displayName);
        if (account.IsFailure)
            return Result.Failure<Guid>(account.Error);

        var (user, created) = account.Value;
        if (created)
            _audit.AccountCreated(user.Id, _currentUser.UserId);
        return Result.Success(user.Id);
    }

    /// <summary>The invitation behind <paramref name="token"/>, if it can still be accepted.</summary>
    internal async Task<(InvitationState State, Invitation? Invitation)> FindAsync(string token, CancellationToken cancellationToken)
    {
        var hash = Hash(token);
        var invitation = await _store.Invitations.Include(entry => entry.User)
            .SingleOrDefaultAsync(entry => entry.TokenHash == hash, cancellationToken);

        return invitation switch
        {
            null => (InvitationState.NotFound, null),
            { AcceptedAtUtc: not null } => (InvitationState.Used, invitation),
            _ when invitation.ExpiresAtUtc <= _timeProvider.GetUtcNow() => (InvitationState.Expired, invitation),
            { User.EmailConfirmed: true } => (InvitationState.AccountExists, invitation),
            _ => (InvitationState.Pending, invitation)
        };
    }

    /// <summary>
    /// Accepts the invitation: sets <paramref name="password"/> and confirms the address of an account that isn't
    /// confirmed yet. The invitation is marked used first, in one conditional update, so two requests with one link
    /// accept it once; the mark, the password and the confirmation commit together, so a password step that fails (its
    /// save lost to a concurrent write of the account) leaves the invitation unused.
    /// </summary>
    internal async Task<(InvitationState State, IReadOnlyList<string> Errors)> AcceptAsync(
        string token, string password, CancellationToken cancellationToken)
    {
        var (state, invitation) = await FindAsync(token, cancellationToken);
        if (state != InvitationState.Pending)
            return (state, []);

        var user = invitation!.User;
        var errors = new List<string>();
        foreach (var validator in _users.PasswordValidators)
            errors.AddRange((await validator.ValidateAsync(_users, user, password)).Errors.Select(error => error.Description));
        if (errors.Count > 0)
            return (InvitationState.PasswordRejected, errors);

        // A transaction of our own must run inside the execution strategy (EF Core refuses it outside a retrying one).
        // A retry can't succeed, though: Identity's saves accept their changes, so after a rolled-back first attempt the
        // tracked user carries the stamp that attempt wrote, and the replay fails on the concurrency stamp. That is the
        // safe side (nothing is applied twice); the caller gets a refusal and asks again (R-139).
        var strategy = _store.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(() => MarkAndSetPasswordAsync(invitation, password, cancellationToken));
    }

    // The mark, the password and the confirmation commit together: a step that fails rolls the mark back (V8-6).
    private async Task<(InvitationState State, IReadOnlyList<string> Errors)> MarkAndSetPasswordAsync(
        Invitation invitation, string password, CancellationToken cancellationToken)
    {
        // Disposed without a commit, it rolls back.
        await using var transaction = await _store.Database.BeginTransactionAsync(cancellationToken);

        // The update holds the row until the commit: a concurrent one with the same link waits, then matches nothing. It
        // checks the end again: the invitation was found pending before the password policy ran, and may have expired since.
        var now = _timeProvider.GetUtcNow();
        var marked = await _store.Invitations
            .Where(entry => entry.Id == invitation.Id && entry.AcceptedAtUtc == null && entry.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(set => set.SetProperty(entry => entry.AcceptedAtUtc, now), cancellationToken);
        if (marked == 0)
        {
            // Used by a concurrent accept, or expired: the row tells which (the tracked copy still says pending). A row
            // deleted since (its account removed) is refused as used, as before the end was checked here (V10-2).
            var row = await _store.Invitations.AsNoTracking()
                .Where(entry => entry.Id == invitation.Id)
                .Select(entry => new { entry.AcceptedAtUtc })
                .SingleOrDefaultAsync(cancellationToken);
            return (row is { AcceptedAtUtc: null } ? InvitationState.Expired : InvitationState.Used, []);
        }

        // An unconfirmed account that registered with a password gets the new one: holding the link is holding the mailbox.
        var user = invitation.User;
        var setPassword = await _users.HasPasswordAsync(user)
            ? await _users.ResetPasswordAsync(user, await _users.GeneratePasswordResetTokenAsync(user), password)
            : await _users.AddPasswordAsync(user, password);
        if (!setPassword.Succeeded)
            return (InvitationState.PasswordRejected, setPassword.Errors.Select(error => error.Description).ToList());

        var confirmed = await _users.ConfirmEmailAsync(user, await _users.GenerateEmailConfirmationTokenAsync(user));
        if (!confirmed.Succeeded)
            throw new InvalidOperationException("Confirming the invited account's email failed: "
                                                + string.Join(", ", confirmed.Errors.Select(error => error.Code)));

        await transaction.CommitAsync(cancellationToken);
        _audit.InvitationAccepted(user.Id);
        return (InvitationState.Accepted, []);
    }

    // The address's account: the existing one unchanged, or a new one without a password. Created is true only for the
    // call that added it.
    private async Task<Result<(ApplicationUser User, bool Created)>> FindOrCreateAsync(string email, string? displayName)
    {
        if (await _users.FindByEmailAsync(email) is { } existing)
            return Result.Success((existing, false));

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            DisplayName = displayName,
            CreatedAtUtc = _timeProvider.GetUtcNow()
        };
        // Like registration: with the seed's User role when it exists (AccountEndpoints.Register).
        var created = await _users.CreateInRoleAsync(_store, user, password: null, IdentityRoles.User);
        if (!created.Succeeded)
        {
            if (!created.Errors.Any(error => error.Code is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName)))
                return Result.Failure<(ApplicationUser, bool)>(InvalidEmail);

            // A concurrent call (or registration) created the account first: take that one, as a moment later would have.
            // A user name held by an account with another address is a conflict.
            return await _users.FindByEmailAsync(email) is { } concurrent
                ? Result.Success((concurrent, false))
                : Result.Failure<(ApplicationUser, bool)>(AddressTaken);
        }

        return Result.Success((user, true));
    }

    private static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>Where an invitation stands, or what accepting it decided.</summary>
internal enum InvitationState
{
    Pending,
    NotFound,
    Used,
    Expired,

    // A confirmed account: the invitation sets no password (D-091 (5)).
    AccountExists,

    // The password breaks the policy, or its save lost to a concurrent write of the account; the invitation stays unused.
    PasswordRejected,
    Accepted
}
