using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NovaCore.Abstractions.Identity;
using NovaCore.AspNetCore.Auth;
using NovaCore.AspNetCore.Authorization;
using OpenIddict.Abstractions;

namespace NovaCore.Identity.OpenIddict;

/// <summary>
/// The account API under <c>/api/v1/auth</c> (the Identity module's paths): self-service registration, email
/// confirmation and sending the confirmation again (anonymous; none of them reveals whether an address has an account),
/// and for the signed-in caller: who am I, change password, sign out everywhere, and authenticator-app two-factor
/// authentication.
/// </summary>
internal static class AccountEndpoints
{
    public const string ConfirmEmailPath = "api/v1/auth/confirm-email";

    private static readonly MessageResponse GenericAccepted =
        new("If the email address is new, a confirmation link has been sent.");

    private static readonly MessageResponse ConfirmationResent =
        new("If the address belongs to an account that isn't confirmed yet, a new confirmation link has been sent.");

    // The account's save lost to a concurrent write of it, so the change didn't happen.
    private static readonly MessageResponse ChangedMeanwhile =
        new("The account was changed by another request, so nothing was saved. Try again.");

    // The same after an authenticator code was accepted: a code works once.
    private static readonly MessageResponse ChangedMeanwhileCodeUsed =
        new("The account was changed by another request, so nothing was saved. Try again with a new authenticator code.");

    // "Sign out everywhere" without a new security stamp, lost to concurrent writes or refused by a user validator.
    private static readonly MessageResponse SignedOutInPart =
        new("The refresh tokens were revoked, but the account couldn't be saved, so a browser may still be signed in. Try again.");

    [SuppressMessage("Maintainability", "CA1506:Avoid excessive class coupling",
        Justification = "The account API's route table: one Map call per endpoint, each naming its handler and the types of its request and response (docs/plan/RESEARCH.md R-117).")]
    public static RouteGroupBuilder Map(IEndpointRouteBuilder endpoints, bool allowRegistration)
    {
        var auth = endpoints.MapGroup("/api/v1/auth").WithTags("Auth").RequireRateLimiting("strict");

        // Identity:SignIn:AllowRegistration (S-7): off, nobody registers; confirming an address stays for the accounts
        // registered before.
        if (allowRegistration)
        {
            auth.MapPost("/register", Register)
                .WithName("Register")
                .WithSummary("Register a new account (sends an email confirmation link)")
                .ProducesProblem(StatusCodes.Status429TooManyRequests)
                .AllowAnonymous();
        }

        auth.MapGet("/confirm-email", ConfirmEmail)
            .WithName("ConfirmEmail")
            .WithSummary("Confirm an email address using the token from the confirmation link")
            .AddOpenApiOperationTransformer(BindingProblemResponse.AddAsync)
            .AllowAnonymous();

        auth.MapPost("/resend-confirmation-email", ResendConfirmationEmail)
            .WithName("ResendConfirmationEmail")
            .WithSummary("Send the email confirmation link again (only to an account that isn't confirmed yet)")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        auth.MapGet("/me", Me)
            .WithName("Me").WithSummary("Current principal: id, email, roles, permissions")
            .RequireAuthorization();

        auth.MapPost("/logout-all", LogoutAll)
            .WithName("LogoutAll").WithSummary("Revoke every refresh token and sign-in session of the current user")
            .RequireAuthorization();

        auth.MapPost("/change-password", ChangePassword)
            .WithName("ChangePassword").WithSummary("Change password (revokes all sessions)")
            .RequireAuthorization();

        auth.MapPost("/2fa/setup", SetUpTwoFactor)
            .WithName("TwoFactorSetup").WithSummary("Get the authenticator shared key + otpauth URI (needs the password; 409 once 2FA is enabled)")
            .RequireAuthorization();

        auth.MapPost("/2fa/enable", EnableTwoFactor)
            .WithName("TwoFactorEnable")
            .WithSummary("Enable 2FA with the password and a TOTP code; returns new recovery codes, also when 2FA is already on (ends every session when it turns 2FA on)")
            .RequireAuthorization();

        auth.MapPost("/2fa/disable", DisableTwoFactor)
            .WithName("TwoFactorDisable").WithSummary("Disable 2FA with the password and a TOTP code (ends every session)")
            .RequireAuthorization();

        return auth;
    }

    private static async Task<Results<Ok<MessageResponse>, ValidationProblem, ProblemHttpResult>> Register(
        RegisterRequest request,
        HttpContext context,
        UserManager<ApplicationUser> users,
        IdentityServerDbContext store,
        EmailQueue emails,
        EmailRecipientLimit recipientLimit,
        SecurityAuditLogger audit,
        DummyPasswordHash dummyHash,
        IOptions<JwtOptions> jwt,
        TimeProvider timeProvider)
    {
        // Counted before the lookup, so every address is limited alike (EmailRecipientLimit).
        if (!recipientLimit.TryAcquire(users.NormalizeEmail(request.Email), out var retryAfter))
            return EmailRecipientLimit.TooManyEmails(context, retryAfter);

        if (await users.FindByEmailAsync(request.Email) is { } existing)
            return await RegisterAgainAsync(request.Password, existing, users, emails, audit, dummyHash, jwt.Value);

        var user = new ApplicationUser
        {
            UserName = request.Email,
            Email = request.Email,
            DisplayName = request.DisplayName,
            CreatedAtUtc = timeProvider.GetUtcNow()
        };

        // The seed creates the User role. Without it (seeding off) there are no roles yet, and the account starts without
        // one; the admin API grants roles later.
        var result = await users.CreateInRoleAsync(store, user, request.Password, IdentityRoles.User);
        if (!result.Succeeded)
        {
            if (!result.Errors.All(error => error.Code.Contains("Duplicate", StringComparison.OrdinalIgnoreCase)))
                return PasswordProblem(result.Errors.Select(error => error.Description).ToArray());

            // A concurrent registration created the account first: two claims to an address nobody has proven yet, as in
            // RegisterAgainAsync. The passwords aren't compared: that second hash would tell a new address from one with an
            // account, by the time the answer takes. Another account may hold the address as its user name instead; the
            // answer is a new one's either way.
            if (await users.FindByEmailAsync(request.Email) is { EmailConfirmed: false } concurrent)
                await SettleClaimsAsync(concurrent, users, emails, audit, jwt.Value);
            return TypedResults.Ok(GenericAccepted);
        }

        await SendConfirmationAsync(users, emails, jwt.Value, user);

        audit.UserRegistered(user.Id);
        return TypedResults.Ok(GenericAccepted);
    }

    // An address that has an account answers like a new one and costs what a new one costs: the password policy, then one
    // password hash (CreateAsync's). A confirmed account changes nothing. An unconfirmed one registered again with its own
    // password changes nothing either (the person asks for the link again). Any other password means two people claim an
    // address nobody has proven yet, and a confirmation link mustn't settle it in favour of the first password: whoever
    // opens it holds the mailbox, not necessarily that password (pre-account hijacking, docs/plan/RESEARCH.md R-155). So
    // the account's password goes, which renews the security stamp and voids every confirmation link sent so far, and
    // the mailbox gets a link that sets the password and confirms the address in one step, as an invitation does.
    private static async Task<Results<Ok<MessageResponse>, ValidationProblem, ProblemHttpResult>> RegisterAgainAsync(
        string password,
        ApplicationUser existing,
        UserManager<ApplicationUser> users,
        EmailQueue emails,
        SecurityAuditLogger audit,
        DummyPasswordHash dummyHash,
        JwtOptions jwt)
    {
        var errors = new List<string>();
        foreach (var validator in users.PasswordValidators)
            errors.AddRange((await validator.ValidateAsync(users, existing, password)).Errors.Select(error => error.Description));
        if (errors.Count > 0)
            return PasswordProblem([.. errors]);

        var hasPassword = await users.HasPasswordAsync(existing);
        if (existing.EmailConfirmed || !hasPassword)
            dummyHash.Check(users.PasswordHasher, password);
        else if (await users.CheckPasswordAsync(existing, password))
            return TypedResults.Ok(GenericAccepted);

        if (!existing.EmailConfirmed)
            await SettleClaimsAsync(existing, users, emails, audit, jwt);
        return TypedResults.Ok(GenericAccepted);
    }

    // Takes the unconfirmed account's password, if it has one, and sends its mailbox the link that sets one.
    private static async Task SettleClaimsAsync(
        ApplicationUser existing, UserManager<ApplicationUser> users, EmailQueue emails, SecurityAuditLogger audit, JwtOptions jwt)
    {
        // A removal that loses to a concurrent write is repeated, unless that write confirmed the account: then its password
        // is the mailbox owner's.
        if (await users.HasPasswordAsync(existing)
            && (!(await ((LostWriteRepeatingUsers)users).RemoveUnprovenPasswordAsync(existing)).Succeeded || existing.EmailConfirmed))
            return;

        var link = EmailLinks.Create(jwt, PasswordResetPage.ResetPath, existing.Id, await users.GeneratePasswordResetTokenAsync(existing));
        // Queued, not sent here, like every email of the provider (EmailQueue).
        emails.Enqueue(new AccountEmail
        {
            Kind = AccountEmailKind.PasswordSetup,
            ToEmail = existing.Email!,
            Subject = "Set your password",
            HtmlBody = "This address was registered again before anyone confirmed it, so no password chosen at registration works. "
                + $"If you are registering, set your password here; it also confirms the address: <a href=\"{HtmlEncoder.Default.Encode(link)}\">Set your password</a>. "
                + "If you didn't register, ignore this email.",
            Link = link
        });
        audit.RegistrationRepeated(existing.Id);
    }

    // Identity's /resendConfirmationEmail sends to a confirmed account too; here only an unconfirmed one gets a link, so
    // nobody can have emails sent to a confirmed address. The answer is the same either way (RESEARCH R-084). An account
    // without a password (an invited one, or one whose registration was repeated) gets none either: only setting its
    // password confirms it, through the invitation or the link the repeated registration sent (S-2).
    private static async Task<Results<Ok<MessageResponse>, ProblemHttpResult>> ResendConfirmationEmail(
        ResendConfirmationEmailRequest request,
        HttpContext context,
        UserManager<ApplicationUser> users,
        EmailQueue emails,
        EmailRecipientLimit recipientLimit,
        IOptions<JwtOptions> jwt)
    {
        if (!recipientLimit.TryAcquire(users.NormalizeEmail(request.Email), out var retryAfter))
            return EmailRecipientLimit.TooManyEmails(context, retryAfter);

        var user = await users.FindByEmailAsync(request.Email);
        if (user is not null && !await users.IsEmailConfirmedAsync(user) && await users.HasPasswordAsync(user))
            await SendConfirmationAsync(users, emails, jwt.Value, user);

        return TypedResults.Ok(ConfirmationResent);
    }

    private static async Task SendConfirmationAsync(UserManager<ApplicationUser> users, EmailQueue emails, JwtOptions jwt, ApplicationUser user)
    {
        var link = EmailLinks.Create(jwt, ConfirmEmailPath, user.Id, await users.GenerateEmailConfirmationTokenAsync(user));

        // Queued, not sent here: the answer mustn't wait for the mail server, or its timing would reveal the account.
        emails.Enqueue(new AccountEmail
        {
            Kind = AccountEmailKind.EmailConfirmation,
            ToEmail = user.Email!,
            Subject = "Confirm your account",
            HtmlBody = $"Welcome! Confirm your email address: <a href=\"{link}\">Confirm</a>",
            Link = link
        });
    }

    internal sealed record MeResponse(
        string UserId, string? UserName, string? Email, IReadOnlyCollection<string> Roles, IReadOnlyCollection<string> Permissions);

    // The permissions are the ones the core resolved on the server for this request, not the token's.
    private static Results<Ok<MeResponse>, UnauthorizedHttpResult> Me(ICurrentUser currentUser) =>
        currentUser is { IsAuthenticated: true, UserId: { } userId }
            ? TypedResults.Ok(new MeResponse(userId, currentUser.UserName, currentUser.Email, currentUser.Roles, currentUser.Permissions))
            : TypedResults.Unauthorized();

    private static async Task<Results<NoContent, Conflict<MessageResponse>, UnauthorizedHttpResult>> LogoutAll(
        UserManager<ApplicationUser> users,
        ICurrentUser currentUser,
        IOpenIddictTokenManager tokens,
        IOpenIddictAuthorizationManager authorizations,
        SecurityAuditLogger audit)
    {
        var user = await FindAsync(users, currentUser);
        if (user is null)
            return TypedResults.Unauthorized();

        // A new security stamp ends the provider's sign-in cookie on its next use. LostWriteRepeatingUsers repeats one lost
        // to a concurrent write of the account. The refresh tokens end without it too: a user validator the account no
        // longer passes refuses the stamp every time, and would otherwise keep them alive for good. A stolen cookie still
        // stays signed in then, so the answer isn't a success.
        var stamped = await users.UpdateSecurityStampAsync(user);
        await RevokeSessionsAsync(user, tokens, authorizations);
        audit.SessionsRevoked(user.Id, "logout-all");
        return stamped.Succeeded ? TypedResults.NoContent() : TypedResults.Conflict(SignedOutInPart);
    }

    private static async Task<Results<NoContent, ValidationProblem, UnauthorizedHttpResult>> ChangePassword(
        ChangePasswordRequest request,
        UserManager<ApplicationUser> users,
        ICurrentUser currentUser,
        IOpenIddictTokenManager tokens,
        IOpenIddictAuthorizationManager authorizations,
        SecurityAuditLogger audit,
        HttpContext context)
    {
        var user = await FindAsync(users, currentUser);
        if (user is null)
            return TypedResults.Unauthorized();

        // Like the sign-in page: a locked account changes nothing and a wrong current password counts toward lockout, so a
        // stolen access token can't guess the password more often than the sign-in page allows. ChangePasswordAsync checks
        // the password itself, so it is hashed once.
        if (await users.IsLockedOutAsync(user))
            return PasswordProblem(["The account is locked. Try again later."]);

        // ChangePasswordAsync also renews the security stamp, which ends the provider's sign-in cookie.
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(error => string.Equals(error.Code, nameof(IdentityErrorDescriber.PasswordMismatch), StringComparison.Ordinal)))
            {
                await users.AccessFailedAsync(user);
                if (await users.IsLockedOutAsync(user))
                    audit.AccountLockedOut(user.Id, context.Connection.RemoteIpAddress?.ToString());
            }

            return PasswordProblem(result.Errors.Select(error => error.Description).ToArray());
        }

        await users.ResetAccessFailedCountAsync(user);

        // Defence in depth: a password change ends every session.
        await RevokeSessionsAsync(user, tokens, authorizations);
        audit.PasswordChanged(user.Id);
        audit.SessionsRevoked(user.Id, "password-changed");
        return TypedResults.NoContent();
    }

    // Refresh tokens and authorizations can be revoked; issued access tokens stay valid until they expire (15 minutes).
    // It takes no token: it follows a saved change (a new password, say), and a client that leaves then must not keep the
    // old sessions alive.
    internal static async Task RevokeSessionsAsync(
        ApplicationUser user,
        IOpenIddictTokenManager tokens,
        IOpenIddictAuthorizationManager authorizations)
    {
        var subject = user.Id.ToString();
        await tokens.RevokeBySubjectAsync(subject, CancellationToken.None);
        await authorizations.RevokeBySubjectAsync(subject, CancellationToken.None);
    }

    internal sealed record TwoFactorSetupResponse(string SharedKey, string AuthenticatorUri);

    internal sealed record RecoveryCodesResponse(string[] RecoveryCodes);

    private static async Task<Results<Ok<TwoFactorSetupResponse>, Conflict<MessageResponse>, ValidationProblem, UnauthorizedHttpResult>> SetUpTwoFactor(
        TwoFactorSetupRequest request,
        UserManager<ApplicationUser> users,
        ICurrentUser currentUser,
        IHostEnvironment environment,
        SecurityAuditLogger audit,
        HttpContext context)
    {
        var user = await FindAsync(users, currentUser);
        if (user is null)
            return TypedResults.Unauthorized();

        if (await ReauthenticateAsync(users, user, request.Password, audit, context) is { } wrongPassword)
            return wrongPassword;

        // An enabled authenticator's key stays secret: with it, any holder of an access token could compute codes and
        // turn two-factor authentication off. A new authenticator starts after disabling (which takes a code).
        if (await users.GetTwoFactorEnabledAsync(user))
            return TypedResults.Conflict(new MessageResponse("Two-factor authentication is already enabled. Disable it to set up a new authenticator."));

        var key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            // A key that wasn't saved would end up in the authenticator app, and none of its codes would work.
            if (!(await users.ResetAuthenticatorKeyAsync(user)).Succeeded)
                return TypedResults.Conflict(ChangedMeanwhile);

            key = await users.GetAuthenticatorKeyAsync(user);
        }

        // The authenticator app shows the host application's name next to the account.
        var issuer = Uri.EscapeDataString(environment.ApplicationName);
        var account = Uri.EscapeDataString(user.Email ?? user.UserName ?? user.Id.ToString());
        var uri = $"otpauth://totp/{issuer}:{account}?secret={key}&issuer={issuer}&digits=6&period=30";

        return TypedResults.Ok(new TwoFactorSetupResponse(key!, uri));
    }

    // Also the way to new recovery codes while two-factor authentication is on: the same proof, no endpoint of its own.
    private static async Task<Results<Ok<RecoveryCodesResponse>, Conflict<MessageResponse>, ValidationProblem, UnauthorizedHttpResult>> EnableTwoFactor(
        TwoFactorCodeRequest request,
        UserManager<ApplicationUser> users,
        ICurrentUser currentUser,
        HybridCache cache,
        IOpenIddictTokenManager tokens,
        IOpenIddictAuthorizationManager authorizations,
        SecurityAuditLogger audit,
        HttpContext context)
    {
        var user = await FindAsync(users, currentUser);
        if (user is null)
            return TypedResults.Unauthorized();

        if (await VerifyPasswordAndCodeAsync(users, user, request, audit, context) is { } problem)
            return problem;

        // The codes first (null when their save is lost): two-factor authentication never turns on without them, and codes
        // of an account that still has it off do nothing.
        if (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10) is not { } recoveryCodes)
            return TypedResults.Conflict(ChangedMeanwhileCodeUsed);

        if (await users.GetTwoFactorEnabledAsync(user))
        {
            audit.RecoveryCodesRenewed(user.Id);
        }
        else
        {
            if (!(await users.SetTwoFactorEnabledAsync(user, true)).Succeeded)
                return TypedResults.Conflict(ChangedMeanwhileCodeUsed);

            // The sessions so far began without the second factor (a stolen refresh token among them), so they end.
            await RevokeSessionsAsync(user, tokens, authorizations);

            // An administrator's permissions depend on it (IdentityPermissionResolver).
            await cache.RemovePermissionsAsync(user.Id.ToString(), CancellationToken.None);
            audit.TwoFactorEnabled(user.Id);
            audit.SessionsRevoked(user.Id, "two-factor-enabled");
        }

        return TypedResults.Ok(new RecoveryCodesResponse([.. recoveryCodes]));
    }

    private static async Task<Results<NoContent, Conflict<MessageResponse>, ValidationProblem, UnauthorizedHttpResult>> DisableTwoFactor(
        TwoFactorCodeRequest request,
        UserManager<ApplicationUser> users,
        ICurrentUser currentUser,
        HybridCache cache,
        IOpenIddictTokenManager tokens,
        IOpenIddictAuthorizationManager authorizations,
        SecurityAuditLogger audit,
        HttpContext context)
    {
        var user = await FindAsync(users, currentUser);
        if (user is null)
            return TypedResults.Unauthorized();

        if (await VerifyPasswordAndCodeAsync(users, user, request, audit, context) is { } problem)
            return problem;

        // One save for both (the reset saves the account and renews the security stamp, as SetTwoFactorEnabledAsync would):
        // with two, the second could be lost and leave the old key for the next setup.
        user.TwoFactorEnabled = false;
        if (!(await users.ResetAuthenticatorKeyAsync(user)).Succeeded)
            return TypedResults.Conflict(ChangedMeanwhileCodeUsed);

        await RevokeSessionsAsync(user, tokens, authorizations);
        await cache.RemovePermissionsAsync(user.Id.ToString(), CancellationToken.None);
        audit.TwoFactorDisabled(user.Id);
        audit.SessionsRevoked(user.Id, "two-factor-disabled");

        return TypedResults.NoContent();
    }

    // Re-authentication for the two-factor endpoints (ASVS 7.5.1): with an access token alone, nobody sets up, replaces
    // or removes the second factor. As on the sign-in page, a locked account is refused and a wrong password counts
    // toward lockout, so a stolen access token can't guess the password more often there.
    private static async Task<ValidationProblem?> ReauthenticateAsync(
        UserManager<ApplicationUser> users, ApplicationUser user, string password, SecurityAuditLogger audit, HttpContext context)
    {
        if (await users.IsLockedOutAsync(user))
            return PasswordProblem(["The account is locked. Try again later."]);

        if (await users.CheckPasswordAsync(user, password))
            return null;

        await CountFailureAsync(users, user, audit, context);
        return PasswordProblem(["The password is incorrect."]);
    }

    // The sign-in page's rules for the code too: a wrong one counts toward lockout, and only full success resets the count.
    private static async Task<ValidationProblem?> VerifyPasswordAndCodeAsync(
        UserManager<ApplicationUser> users, ApplicationUser user, TwoFactorCodeRequest request, SecurityAuditLogger audit, HttpContext context)
    {
        if (await ReauthenticateAsync(users, user, request.Password, audit, context) is { } wrongPassword)
            return wrongPassword;

        if (!await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, request.Code))
        {
            await CountFailureAsync(users, user, audit, context);
            return InvalidCode();
        }

        await users.ResetAccessFailedCountAsync(user);
        return null;
    }

    private static async Task CountFailureAsync(UserManager<ApplicationUser> users, ApplicationUser user, SecurityAuditLogger audit, HttpContext context)
    {
        await users.AccessFailedAsync(user);
        if (await users.IsLockedOutAsync(user))
            audit.AccountLockedOut(user.Id, context.Connection.RemoteIpAddress?.ToString());
    }

    private static Task<ApplicationUser?> FindAsync(UserManager<ApplicationUser> users, ICurrentUser currentUser) =>
        Guid.TryParse(currentUser.UserId, out var id) ? users.FindByIdAsync(id.ToString()) : Task.FromResult<ApplicationUser?>(null);

    private static ValidationProblem InvalidCode() => TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["code"] = ["The verification code is invalid."]
    });

    private static ValidationProblem PasswordProblem(string[] errors) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal) { ["password"] = errors });

    private static async Task<Results<Ok<MessageResponse>, BadRequest<MessageResponse>>> ConfirmEmail(
        Guid userId,
        string token,
        UserManager<ApplicationUser> users,
        SecurityAuditLogger audit)
    {
        var invalid = TypedResults.BadRequest(new MessageResponse("Invalid or expired confirmation token."));

        // An account without a password is confirmed only together with setting one (S-2): confirming it here would turn
        // its pending invitation into invitation.account_exists, and nobody could sign in to it.
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null || EmailLinks.DecodeToken(token) is not { } decoded || !await users.HasPasswordAsync(user))
            return invalid;

        if (!(await users.ConfirmEmailAsync(user, decoded)).Succeeded)
            return invalid;

        audit.EmailConfirmed(user.Id);
        return TypedResults.Ok(new MessageResponse("Email confirmed. You can now sign in."));
    }
}
