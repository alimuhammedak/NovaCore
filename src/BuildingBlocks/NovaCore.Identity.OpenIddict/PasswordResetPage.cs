using System.ComponentModel.DataAnnotations;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using NovaCore.AspNetCore.Auth;
using OpenIddict.Abstractions;

namespace NovaCore.Identity.OpenIddict;

/// <summary>
/// Password reset, reached from the sign-in page: a form that emails a reset link to a confirmed account, and the page the
/// link opens, which sets a new password. Neither answer reveals whether an address has an account. A reset ends every
/// session of the account, and the user then signs in as usual (OWASP Forgot Password Cheat Sheet; the checks follow
/// Identity's own <c>/forgotPassword</c> and <c>/resetPassword</c>, docs/plan/RESEARCH.md R-084).
/// </summary>
internal static class PasswordResetPage
{
    public const string ForgotPath = "/account/forgot-password";
    public const string ResetPath = "/account/reset-password";

    private const string LinkSent = "If an account uses this address, a link to reset its password has been sent to it.";

    // One answer for an unknown account, an unconfirmed one, a malformed token and an expired or used one.
    private const string InvalidLink = "This link is invalid or has expired. Ask for a new one from the sign-in page.";

    private const string TooManyEmails = "Too many emails were asked for this address. Try again later.";

    private const string InvalidEmail = "Enter a valid email address.";

    private static readonly EmailAddressAttribute EmailAddressCheck = new();

    private const string Mismatch = "The passwords do not match.";

    // The account API's limit (AccountRequests): the password policy sets the minimum.
    private const int MaxPasswordLength = 128;

    public static void Map(RouteGroupBuilder account)
    {
        account.MapGet("/forgot-password", (HttpContext context, IAntiforgery antiforgery) => EmailForm(context, antiforgery, error: null));
        account.MapPost("/forgot-password", RequestLink);

        account.MapGet("/reset-password", (string? userId, string? token, HttpContext context, IAntiforgery antiforgery) =>
            string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(token)
                ? HtmlPage.Message("Reset your password", InvalidLink)
                : PasswordForm(context, antiforgery, userId, token, error: null));
        account.MapPost("/reset-password", Reset);
    }

    private static async Task<IResult> RequestLink(
        HttpContext context,
        IAntiforgery antiforgery,
        UserManager<ApplicationUser> users,
        EmailQueue emails,
        EmailRecipientLimit recipientLimit,
        IOptions<JwtOptions> jwt,
        SecurityAuditLogger audit)
    {
        if (!context.Request.HasFormContentType || !await antiforgery.IsRequestValidAsync(context))
            return Results.BadRequest();

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        string? email = form["Email"];
        if (string.IsNullOrWhiteSpace(email))
            return EmailForm(context, antiforgery, "Enter your email address.");

        // The account API's checks on an address (AccountRequests: EmailAddress, MaxLength), before the limit counts it:
        // a form value may be megabytes long, and the limit keeps a partition per address for its whole window (V6e-2).
        // The answer depends on the input only, so it reveals no account.
        if (email.Length > EmailRecipientLimit.MaxAddressLength || !EmailAddressCheck.IsValid(email))
            return EmailForm(context, antiforgery, InvalidEmail);

        // Counted before the lookup, so every address is limited alike (EmailRecipientLimit).
        if (!recipientLimit.TryAcquire(users.NormalizeEmail(email), out var retryAfter))
        {
            EmailRecipientLimit.SetRetryAfter(context.Response, retryAfter);
            return HtmlPage.Message("Check your email", TooManyEmails, StatusCodes.Status429TooManyRequests);
        }

        // Only a confirmed account gets a link; the answer is the same either way.
        var user = await users.FindByEmailAsync(email);
        if (user is not null && await users.IsEmailConfirmedAsync(user))
        {
            var link = EmailLinks.Create(jwt.Value, ResetPath, user.Id, await users.GeneratePasswordResetTokenAsync(user));
            // Queued, not sent here: the answer mustn't wait for the mail server, or its timing would reveal the account.
            emails.Enqueue(new AccountEmail
            {
                Kind = AccountEmailKind.PasswordResetLink,
                ToEmail = user.Email!,
                Subject = "Reset your password",
                HtmlBody = $"Set a new password: <a href=\"{HtmlEncoder.Default.Encode(link)}\">Reset your password</a>. "
                    + "If you didn't ask for this, ignore this email; your password stays the same.",
                Link = link
            });
            audit.PasswordResetRequested(user.Id);
        }

        return HtmlPage.Message("Check your email", LinkSent);
    }

    private static async Task<IResult> Reset(
        HttpContext context,
        IAntiforgery antiforgery,
        UserManager<ApplicationUser> users,
        IOpenIddictTokenManager tokens,
        IOpenIddictAuthorizationManager authorizations,
        PasswordResetCodes resetCodes,
        SecurityAuditLogger audit)
    {
        if (!context.Request.HasFormContentType || !await antiforgery.IsRequestValidAsync(context))
            return Results.BadRequest();

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        string? userId = form["UserId"], token = form["Token"], password = form["Password"], confirmation = form["ConfirmPassword"];

        if (!Guid.TryParse(userId, out var id) || string.IsNullOrEmpty(token))
            return HtmlPage.Message("Reset your password", InvalidLink);

        if (string.IsNullOrEmpty(password) || !string.Equals(password, confirmation, StringComparison.Ordinal))
            return PasswordForm(context, antiforgery, userId, token, Mismatch);

        if (password.Length > MaxPasswordLength)
            return PasswordForm(context, antiforgery, userId, token, $"Passwords must be at most {MaxPasswordLength} characters.");

        // An unknown account answers like a bad token, and so does an unconfirmed one with a password. An unconfirmed one
        // without a password gets its link from a repeated registration (AccountEndpoints.RegisterAgainAsync): setting the
        // password confirms the address, since holding the link is holding the mailbox, as with an invitation (S-1).
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null || EmailLinks.DecodeToken(token) is not { } decoded)
            return HtmlPage.Message("Reset your password", InvalidLink);

        var confirmed = await users.IsEmailConfirmedAsync(user);
        if (!confirmed && await users.HasPasswordAsync(user))
            return HtmlPage.Message("Reset your password", InvalidLink);

        // The token is checked before the password policy, so a policy error means the link is still good.
        var result = await users.ResetPasswordAsync(user, decoded, password);
        if (!result.Succeeded)
        {
            return result.Errors.Any(error => string.Equals(error.Code, nameof(IdentityErrorDescriber.InvalidToken), StringComparison.Ordinal))
                ? HtmlPage.Message("Reset your password", InvalidLink)
                : PasswordForm(context, antiforgery, userId, token, string.Join(" ", result.Errors.Select(error => error.Description)));
        }

        if (!confirmed)
        {
            var emailConfirmed = await users.ConfirmEmailAsync(user, await users.GenerateEmailConfirmationTokenAsync(user));
            if (!emailConfirmed.Succeeded)
                throw new InvalidOperationException("Confirming the address after its password was set failed: "
                                                    + string.Join(", ", emailConfirmed.Errors.Select(error => error.Code)));
            audit.EmailConfirmed(user.Id);
        }

        // ResetPasswordAsync renewed the security stamp: the link can't be used again and the provider's sign-in cookie
        // ends. The refresh tokens go too, since a reset may follow a compromise.
        await AccountEndpoints.RevokeSessionsAsync(user, tokens, authorizations, context.RequestAborted);
        // The link proves the mailbox too, so codes work again after a run of wrong ones (D-091 (4)).
        await resetCodes.ClearFailuresAsync(user);
        audit.PasswordReset(user.Id);
        audit.SessionsRevoked(user.Id, "password-reset");

        return confirmed
            ? HtmlPage.Message("Password reset", "Your password has been reset. Return to the application and sign in with the new password.")
            : HtmlPage.Message("Password set", "Your password has been set and your email address confirmed. Return to the application and sign in.");
    }

    private static IResult EmailForm(HttpContext context, IAntiforgery antiforgery, string? error) =>
        HtmlPage.Form(context, antiforgery, "Forgot your password?", ForgotPath, [], error, """
            <p>Enter the email address of your account. If it has one, we send it a link to set a new password.</p>
            <p><label for="email">Email</label><br><input id="email" name="Email" type="email" autocomplete="username" required></p>
            """,
            submit: "Send the link");

    private static IResult PasswordForm(HttpContext context, IAntiforgery antiforgery, string userId, string token, string? error) =>
        HtmlPage.Form(context, antiforgery, "Reset your password", ResetPath, [new("UserId", userId), new("Token", token)], error, """
            <p><label for="password">New password</label><br><input id="password" name="Password" type="password" autocomplete="new-password" required></p>
            <p><label for="confirm">New password again</label><br><input id="confirm" name="ConfirmPassword" type="password" autocomplete="new-password" required></p>
            """,
            submit: "Set the password");
}
