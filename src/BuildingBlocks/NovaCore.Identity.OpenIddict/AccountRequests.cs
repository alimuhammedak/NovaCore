using System.ComponentModel.DataAnnotations;

namespace NovaCore.Identity.OpenIddict;

// The request bodies of the account API. They are public because .NET 10's validation source generator only covers
// public types; an internal request would reach its handler unvalidated (docs/plan/RESEARCH.md R-062).

/// <summary>The body of <c>POST /api/v1/auth/register</c>.</summary>
/// <param name="Email">The account's email address, also its user name.</param>
/// <param name="Password">15 to 128 characters and not a commonly used password; no composition rules (NIST SP 800-63B-4).</param>
/// <param name="DisplayName">An optional name to show instead of the email address.</param>
public sealed record RegisterRequest(
    [property: Required, EmailAddress, MaxLength(EmailRecipientLimit.MaxAddressLength)] string Email,
    [property: Required, Length(15, 128)] string Password,
    [property: MaxLength(ApplicationUser.MaxDisplayNameLength)]
    [property: RegularExpression(@"^[^\u0000]*$", ErrorMessage = "The field {0} must not contain a NUL character.")]
    string? DisplayName);

/// <summary>The body of <c>POST /api/v1/auth/resend-confirmation-email</c>.</summary>
/// <param name="Email">The address the account registered with.</param>
public sealed record ResendConfirmationEmailRequest([property: Required, EmailAddress, MaxLength(EmailRecipientLimit.MaxAddressLength)] string Email);

/// <summary>The body of <c>POST /api/v1/auth/2fa/setup</c>.</summary>
/// <param name="Password">The account's current password: an access token alone doesn't change the second factor.</param>
public sealed record TwoFactorSetupRequest([property: Required] string Password);

/// <summary>The body of <c>POST /api/v1/auth/2fa/enable</c> and <c>/2fa/disable</c>.</summary>
/// <param name="Password">The account's current password: an access token alone doesn't change the second factor.</param>
/// <param name="Code">The current code from the authenticator app. Each code is accepted once.</param>
public sealed record TwoFactorCodeRequest([property: Required] string Password, [property: Required, Length(6, 8)] string Code);

/// <summary>The body of <c>POST /api/v1/auth/change-password</c>.</summary>
/// <param name="CurrentPassword">The password the caller signs in with now.</param>
/// <param name="NewPassword">15 to 128 characters and not a commonly used password; no composition rules (NIST SP 800-63B-4).</param>
public sealed record ChangePasswordRequest([property: Required] string CurrentPassword, [property: Required, Length(15, 128)] string NewPassword);

/// <summary>The body of <c>POST /api/v1/admin/users/{userId}/roles</c>.</summary>
/// <param name="Role">The name of an existing role.</param>
public sealed record AssignRoleRequest(
    // No NUL, which PostgreSQL refuses in a parameter, and a character that isn't whitespace: the OpenAPI document shows this
    // pattern in place of the one it has for [Required].
    [property: Required, MaxLength(256)]
    [property: RegularExpression(@"^[\s\u0085]*[^\s\u0000\u0085][^\u0000]*$", ErrorMessage = "The field {0} must not contain a NUL character.")]
    string Role);

/// <summary>The body of <c>POST /api/v1/auth/session/login</c>: the password step of a project's own sign-in screen.</summary>
/// <param name="Email">The account's email address.</param>
/// <param name="Password">The account's password.</param>
/// <param name="ReturnUrl">Where the screen goes after signing in, usually the authorization request that sent it there. A path on this host only.</param>
public sealed record SessionSignInRequest(
    [property: Required, MaxLength(256)] string Email,
    [property: Required, MaxLength(1024)] string Password,
    [property: MaxLength(4096), LocalUrl] string? ReturnUrl);

/// <summary>The body of <c>POST /api/v1/auth/session/login/2fa</c>: the code step, after the password step asked for it.</summary>
/// <param name="Code">The current code from the authenticator app, or one of the recovery codes. Each is accepted once.</param>
/// <param name="ReturnUrl">Where the screen goes after signing in. A path on this host only.</param>
public sealed record SessionCodeRequest(
    [property: Required, MaxLength(64)] string Code,
    [property: MaxLength(4096), LocalUrl] string? ReturnUrl);

/// <summary>The body of <c>POST /api/v1/auth/password/forgot</c>.</summary>
/// <param name="Email">The account's email address. Every address gets the same answer; only a confirmed account gets a code.</param>
public sealed record PasswordForgotRequest([property: Required, EmailAddress, MaxLength(EmailRecipientLimit.MaxAddressLength)] string Email);

/// <summary>The body of <c>POST /api/v1/auth/password/reset</c>.</summary>
/// <param name="Email">The account's email address.</param>
/// <param name="Code">The 8-digit code from the email. It works once, for 15 minutes, and for 5 wrong tries.</param>
/// <param name="NewPassword">15 to 128 characters and not a commonly used password; no composition rules (NIST SP 800-63B-4).</param>
public sealed record PasswordResetCodeRequest(
    [property: Required, EmailAddress, MaxLength(EmailRecipientLimit.MaxAddressLength)] string Email,
    [property: Required, Length(8, 8)] string Code,
    [property: Required, Length(15, 128)] string NewPassword);

/// <summary>The body of <c>POST /api/v1/auth/invitations/status</c>.</summary>
/// <param name="Token">The <c>token</c> of the invitation link.</param>
public sealed record InvitationTokenRequest([property: Required, MaxLength(128)] string Token);

/// <summary>The body of <c>POST /api/v1/auth/invitations/accept</c>.</summary>
/// <param name="Token">The <c>token</c> of the invitation link.</param>
/// <param name="Password">15 to 128 characters and not a commonly used password; no composition rules (NIST SP 800-63B-4).</param>
public sealed record InvitationAcceptRequest([property: Required, MaxLength(128)] string Token, [property: Required, Length(15, 128)] string Password);

/// <summary>The body of <c>POST /api/v1/admin/invitations</c>.</summary>
/// <param name="Email">The invited person's email address.</param>
public sealed record InvitationCreateRequest([property: Required, EmailAddress, MaxLength(EmailRecipientLimit.MaxAddressLength)] string Email);
