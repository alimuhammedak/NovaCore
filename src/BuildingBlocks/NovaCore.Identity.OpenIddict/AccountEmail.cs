namespace NovaCore.Identity.OpenIddict;

/// <summary>What an <see cref="AccountEmail"/> is for, and so which template a branded sender picks.</summary>
public enum AccountEmailKind
{
    /// <summary>Confirms the address of a new account. Carries <see cref="AccountEmail.Link"/>.</summary>
    EmailConfirmation = 0,

    /// <summary>
    /// Sets the account's password and confirms its address in one step, after the address was registered again before
    /// anyone confirmed it. Carries <see cref="AccountEmail.Link"/>.
    /// </summary>
    PasswordSetup = 1,

    /// <summary>Resets the password on the provider's page. Carries <see cref="AccountEmail.Link"/>.</summary>
    PasswordResetLink = 2,

    /// <summary>Resets the password on the project's own screen. Carries <see cref="AccountEmail.Code"/>.</summary>
    PasswordResetCode = 3,

    /// <summary>Invites the recipient to an account. Carries <see cref="AccountEmail.Link"/>.</summary>
    Invitation = 4
}

/// <summary>
/// One of the provider's emails, with its kind and its link or code apart from the text, so a sender can write the email
/// in the project's own words without comparing subjects or parsing the HTML (docs/plan/DECISIONS.md D-111 (3)).
/// </summary>
/// <remarks>
/// <see cref="Link"/>, <see cref="Code"/> and <see cref="HtmlBody"/> are credentials: whoever holds them can act on the
/// account. <see cref="ToString"/> leaves them and the address out; don't log them, nor the object with its properties
/// (a destructuring <c>{@Email}</c>).
/// </remarks>
public sealed class AccountEmail
{
    /// <summary>What the email is for.</summary>
    public required AccountEmailKind Kind { get; init; }

    /// <summary>The recipient's address.</summary>
    public required string ToEmail { get; init; }

    /// <summary>The provider's subject line, in English.</summary>
    public required string Subject { get; init; }

    /// <summary>The provider's HTML body, in English. It contains the link or the code.</summary>
    public required string HtmlBody { get; init; }

    /// <summary>
    /// The absolute URL the recipient opens, or <see langword="null"/> when the email carries a code. It is the plain URL:
    /// HTML-encode it before writing it into an HTML body.
    /// </summary>
    public string? Link { get; init; }

    /// <summary>The code the recipient types, or <see langword="null"/> when the email carries a link.</summary>
    public string? Code { get; init; }

    /// <summary>
    /// The name of the tenant a <see cref="AccountEmailKind.Invitation"/> is for, as the product passed it to
    /// <see cref="AccountInvitations.InviteAsync(string, string, CancellationToken)"/>, or <see langword="null"/>. It is plain
    /// text somebody typed: HTML-encode it before writing it into an HTML body.
    /// </summary>
    public string? TenantName { get; init; }

    /// <summary>The type's name and the kind only: no address, name, text, link or code, so it can reach a log.</summary>
    /// <returns>For example <c>AccountEmail { Kind = Invitation }</c>.</returns>
    public override string ToString() => $"{nameof(AccountEmail)} {{ {nameof(Kind)} = {Kind} }}";
}
