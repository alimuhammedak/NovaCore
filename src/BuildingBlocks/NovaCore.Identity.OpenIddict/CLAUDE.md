# CLAUDE.md — NovaCore.Identity.OpenIddict (the identity provider)

Subtree rules for the identity provider add-on. This is the security boundary: changes here are high-risk. It replaced
the `NovaCore.Modules.Identity` module in phase 3b (DECISIONS D-025…D-029); these are that module's invariants, carried
over, plus the provider's own. Design sources: OWASP Authentication / Password Storage / OAuth2 cheat sheets, RFC 9700
(OAuth 2.0 Security BCP), RFC 9068 (JWT access tokens), OpenIddict's docs and samples (RESEARCH R-059).

## Shape

- `builder.AddCoreIdentityServer()` + `app.MapCoreIdentityServer()`. The host registers `IdentityServerDbContext` with its
  provider (`AddModuleDbContext`, `MigrationsAssembly`) and owns the migrations (R-060); the package ships none.
- The core validates this provider's access tokens like any provider's: `Jwt:Authority` is this host, the issuer is set
  from it, discovery + JWKS over HTTP (to itself). Access tokens are signed, **unencrypted** JWTs (`DisableAccessTokenEncryption`,
  D-026 (3)); don't switch to OpenIddict.Validation or encrypted tokens without reopening D-026.
- Keys: ephemeral in Development only. Anywhere else the host adds certificates with OpenIddict's own API; `ValidateOnStart`
  stops the host without them. Don't wrap OpenIddict's key API (Y-15).
- Tested on `tests/.../IdentityServer/IdentityServerTestHost` (core + this add-on only) and, for the Api's wiring, on
  `IdentityServerWiringTests`.

## Invariants — do not regress these

- **`AddIdentityCore`, never `AddIdentity`/`AddDefaultIdentity`.** The API's default scheme is JWT bearer. The provider's
  sign-in session uses Identity's cookies added with the parameterless `AddAuthentication()` (R-061); only `/connect/*`,
  `/account/*` and `/api/v1/auth/session/*` read them.
- **Hardening (keep these values or stronger):** PBKDF2 `IterationCount = 600_000`; password length-first
  (`RequiredLength = 15`, no composition rules, NIST SP 800-63B-4) and no common password (`CommonPasswordValidator`, a
  singleton over the embedded `CommonPasswords.txt` from SecLists, MIT notice in its header; no outside call); lockout 5 attempts / 15 min, new accounts included; a wrong 2FA code
  counts as a failed access, a recovery code included (`SignInManager` neither checks lockout nor counts a wrong
  recovery code, so `SignInFlow` does both before and after redeeming it, R-085); `RequireConfirmedEmail = true`;
  `RequireUniqueEmail = true`. Cookies: the application and two-factor cookies are `Secure` always; antiforgery's is
  `Always` outside Development and `SameAsRequest` in it (its default is never Secure; `Always` fails a plain-http page,
  R-104).
- **An authenticator code works once** (ASVS 6.5.1): `SingleUseAuthenticatorTokenProvider` replaces Identity's
  `Authenticator` provider, lets Identity verify the code (±2 steps), then refuses a code accepted in the last five
  steps and records the new one in a user token. The save carries the user's concurrency stamp, so two requests racing
  with one code let one in. A user's first code adds the token, so the loser of that race fails on the token's key
  instead; the user store (`HashedRecoveryCodesUserStore.UpdateAsync`) reports that as a concurrency failure too, so the
  code is refused, never a 500 (D-058). The codes are compared as numbers, like Identity does (`012345` is `12345`). Every TOTP
  check (sign-in, enable, disable) goes through `UserManager.VerifyTwoFactorTokenAsync`, never around it (D-053 (2)).
- **Recovery codes are stored hashed** (ASVS 6.5.2): `HashedRecoveryCodesUserStore` (Identity's EF user store, registered
  before `AddEntityFrameworkStores`) keeps them as `PasswordHasher` hashes with its defaults (PBKDF2-HMAC-SHA512,
  100,000 iterations; not the host's 600,000, since a sign-in tries up to ten) under its own token name. Identity's
  plain-text slot is never read (D-053 (3)).
- **Protocol:** Authorization Code with PKCE **S256 only** (`plain` removed, D-029 (1)); refresh tokens rotate, and a
  redeemed one reused after OpenIddict's 30 s leeway revokes every token of its authorization and, since OpenIddict
  7.10, the authorization itself (R-165): a token stored while the chain is being revoked is refused too, and the client
  must start a new authorization request, which creates a new authorization. Of two refreshes that overlap with one
  token, the one that loses the race gets `invalid_grant` and revokes nothing within the leeway. Access tokens 15 minutes,
  refresh tokens 7 days from the sign-in, not from the last refresh (`DisableSlidingRefreshTokenExpiration`, F6b.4e). The token endpoint re-checks the account on every refresh (exists, can sign in, not locked out)
  and rewrites the roles. The API takes only `typ: at+jwt` (RFC 9068 §4): the add-on post-configures JwtBearer's
  `ValidTypes`, the core doesn't (other providers, e.g. Entra, say `JWT`; D-053 (8)). `/connect/authorize` and the
  `/account` group carry `DisableCorsAttribute` (RFC 9700 §2.6): the core's policy allows credentials for configured
  origins. The token endpoint keeps CORS for single-page apps.
- **Anti-enumeration:** the sign-in page shows one message for an unknown account, a wrong password and a locked
  account; the "confirm your email" message comes only after the right password. `SignInManager` answers `NotAllowed`
  before it looks at the password, so `SignInFlow` checks the password itself and counts a wrong one (D-030 (1)).
  An unknown email and a locked account cost a password hash like a wrong password (`DummyPasswordHash`, made once by
  the host's hasher; `SignInManager` answers a locked account before the password), so the answer's timing doesn't
  reveal accounts either (R-087, R-138). Registration answers an existing address like a new one, at the cost of one
  password hash either way (CreateAsync's, or the account's password check or the dummy). **Pre-account hijacking**
  (S-1, R-155): a registration with another password for an unconfirmed account removes the account's password (the
  stamp renews, so every confirmation link sent so far dies) and emails a `/account/reset-password` link, which sets
  the password and confirms the address in one step, like an invitation; the same password again, or a confirmed
  account, changes nothing. Two registrations of a new address at once settle the same way: the one whose insert loses
  removes the winner's password, without comparing the two (a second hash would show in the answer's time that the address
  was new). A removal lost to another write is repeated, unless that write confirmed the account. Never let a confirmation link activate a password the mailbox's owner didn't set.
  Resending the confirmation answers every address alike and emails only an unconfirmed account with a password; an
  account without one (invited, or a repeated registration's) is confirmed only together with setting its password,
  so `confirm-email` refuses it too and nobody can turn a pending invitation into `invitation.account_exists` (S-2). The password reset form answers every address alike and emails only a confirmed
  account; the reset page answers an unknown account, and an unconfirmed one with a password, like a bad token (R-084);
  an unconfirmed one without a password is confirmed when the page sets its password, in the same save (S-1). Those three never wait
  for the mail server: they queue the email (`EmailQueue`, a bounded in-memory channel read by a `BackgroundService`
  that sends through the host's `IEmailSender`, one at a time), so the response time doesn't reveal the account either
  (F6b.6a, R-105, ASVS 6.3.8). A queued email is lost if the process stops; a failed send is logged without the address
  or the body, and so is one that takes longer than a minute (its token is cancelled and the queue goes on, also when the
  sender ignores the token). A full queue never makes the request wait (that would reveal the account again): the email is dropped
  and logged (D-055 (1)). Send new emails the same way, never by awaiting `IEmailSender` in a handler.
  **The email is typed** (D-111 (3)): the queue carries an `AccountEmail` (kind, address, subject, HTML, and the link or
  the code on its own) and calls `IEmailSender.SendAsync(AccountEmail, CancellationToken)`, whose default body falls back
  to the text-only member, so a sender written before it gets the same email. A new email gets its own
  `AccountEmailKind` (appended; the values are public API) and sets `Link` or `Code`. `AccountEmail` stays a class whose
  `ToString` prints the kind only: a record's would print the credentials.
  **A limit per recipient** (S-6, R-157): the anonymous endpoints that email an address (register, resend, the reset
  link form, `/password/forgot`) first call `EmailRecipientLimit.TryAcquire(users.NormalizeEmail(email), out retryAfter)`,
  before the account lookup and any side effect, and answer `EmailRecipientLimit.TooManyEmails(context, retryAfter)` (429,
  `account.too_many_emails`; the HTML form a 429 page with `SetRetryAfter`) when it refuses: every address is counted
  alike, so the 429 reveals no account, and a refused request issues no code. `Retry-After` is what is left of the
  address's own window (`RecipientWindow`, on `TimeProvider`: .NET 10's fixed-window limiter reports the whole window,
  D-111 (5)); never derive it from anything the account lookup returned. `Identity:EmailLimit` (5 per 3600 s by
  default), in memory per instance. A new anonymous endpoint that emails an address does the same. The address is validated before it is
  counted (`EmailAddress`, at most `EmailRecipientLimit.MaxAddressLength`, 256; an HTML form checks it itself), and the
  limit refuses a longer key without a partition (V6e-2): every partition stays for its window.
- **Password reset:** the link carries an Identity token that `ResetPasswordAsync` uses up (it renews the security
  stamp), the new password is typed twice, and a reset revokes every token and authorization of the user like a
  password change. It never signs the user in. A missing `User` role (seeding off) leaves a new account without a role
  instead of failing the registration.
- **Sign-in age:** `auth_time` and `max_age` read the sign-in time the cookie's `OnSigningIn` records in its
  properties, never the cookie's `IssuedUtc`, which moves on every renewal (sliding expiration, the zero-interval stamp
  check; D-030 (2), R-067).
- **Two-factor keys stay secret once enabled:** `/2fa/setup` answers 409 while 2FA is on; a new authenticator starts
  after `/2fa/disable`, which takes a code (D-030 (3)).
- **The second factor changes only with the password** (ASVS 7.5.1, D-053 (4)): `/2fa/setup` takes `{ password }`,
  `/2fa/enable` and `/2fa/disable` take `{ password, code }`. A locked account is refused; a wrong password or code counts
  toward lockout and only full success resets the count, as on the sign-in page. `/2fa/enable` while 2FA is on returns
  new recovery codes (no endpoint of its own). Turning 2FA on or off revokes every refresh token and authorization of
  the user. No `amr`/`acr` or step-up in the token: permissions follow the person on the server, not the token.
- **Claims contract:** access tokens carry `sub`, `name`, `email`, `role` (the names in `NovaClaims`). **Never
  permissions, never the security stamp:** the core resolves permissions per request (`IdentityPermissionResolver`: role
  claims, read in one join whatever the number of roles (`IdentityServerPermissionResolverTests` counts the queries),
  + direct `permission` claims for a Guid `sub`, every declared permission for an `Administrator` member with
  two-factor authentication on (without it the role gives nothing, D-053 (5); turning 2FA on or off drops the cache),
  `Identity:Clients:n:Permissions` for a service client's id). The core has no super-admin role: the token's `role`
  claim is informational and never passes a permission check (D-036 (2)). The core's
  claims transformation runs on OpenIddict's scheme too, so a principal copied into a token drops `permission` claims
  (D-029 (3)).
- **Role changes (F6b.2, D-053 (6)):** the admin API drops the user's cached permissions
  (`HybridCache.RemovePermissionsAsync`, a tag: the stamp in the cache key is unknown here) and revokes their refresh
  tokens and authorizations on every grant or removal. Granting or removing `Administrator` (compared normalized, so
  `administrator` is the same role), or any role whose permission claims include an `identity:*` one, also needs
  `identity:roles:manage`: `identity:users:manage` alone would let its holder make themselves an administrator, directly
  or through a product's role that holds `identity:roles:manage` (S-4). The last member with two-factor authentication (the only kind the role
  counts for) keeps the role (409): the check and the removal are one transaction that first locks the role's row with an
  update that changes nothing, so two administrators removed at once can't both go. The seed gives the User role the
  `Identity:Seed:UserPermissions` list (D-047, D-053 (7)), never a naming rule; the list is checked on start: declared
  by a module, no `identity:*`. Anything else that changes what the
  resolver returns for a user must drop the cache the same way (the 2FA endpoints do).
- **The store is pruned:** `ExpiredTokenPruner` (a `BackgroundService`, a pass at startup, then hourly) calls
  OpenIddict's `PruneAsync` for tokens, then authorizations, with a 14-day minimum lifespan (OpenIddict.Quartz's defaults,
  R-088). Keep the lifespan longer than the refresh token lifetime, so a reused refresh token is still found and revokes
  its chain and its authorization. A failed step is logged (a failed token step doesn't skip the authorizations) and the
  next pass tries again; it never stops the host.
- **Sign-out asks first:** `/connect/endsession` shows a signed-in browser a question whose form posts the request's
  parameters back with an antiforgery token; only that POST signs out (logout CSRF, RP-Initiated Logout §2, R-086). A
  signed-out browser goes straight on to the post-logout redirect.
- **JSON sign-out** (D-111 (4)): `POST /api/v1/auth/session/logout` shares `ConnectEndpoints.SignOutSessionAsync` with
  `/connect/endsession` (the audit event only when somebody was signed in, then the application cookie) and also clears a
  pending two-factor cookie. 204 without a session too; the antiforgery token is required either way, there is no
  question. It revokes no token and doesn't renew the security stamp: the client revokes its refresh token at
  `/connect/revoke`, "sign out everywhere" is `/api/v1/auth/logout-all`. Antiforgery tokens are bound to
  `HttpContext.User`, which the bearer token sets and the session cookie doesn't: a token fetched before signing in stays
  valid, one fetched without `Authorization` fails a request that sends it.
- **Anonymous by declaration:** the core's fallback policy closes every endpoint without authorization metadata, so the
  protocol endpoints (`ConnectEndpoints`) and the sign-in pages (`/account` group) carry `.AllowAnonymous()`; the
  handlers read the sign-in session themselves. OpenIddict's own endpoints (discovery, JWKS, revocation) answer in the
  authentication middleware, before authorization.
- **Pages and forms:** plain HTML (the core's CSP forbids scripts and styles), rendered by `HtmlPage`; antiforgery
  checked in the handler with `IAntiforgery.IsRequestValidAsync` (the pipeline has no antiforgery middleware, R-061),
  redirects to local URLs only. The `/account` group (anonymous, out of the OpenAPI document, `strict` rate limit) is
  created once in `MapCoreIdentityServer`.
- **Links from configuration, never from the request:** the emailed links (confirmation, password reset) come from
  `EmailLinks`, which starts them from `Jwt:Authority`, not the Host header.
- **Validated request bodies are public records** (`AccountRequests.cs`): .NET 10's validation generator skips internal
  types (R-062). Endpoint classes stay internal.
- **Audit, don't print secrets.** Security events go through `SecurityAuditLogger` (`SECURITY` prefix), naming the
  account by its id: no email address, not even masked (Y-35, CodeQL `cs/exposure-of-sensitive-information`, F6b.6d).
  Never log passwords, codes, raw tokens or full JWTs.
- **A lost save is never a success.** The user store saves the account with its concurrency stamp, so a `UserManager`
  write that overlaps another request's returns `ConcurrencyFailure` and changes nothing: check every `IdentityResult`
  before the audit event, the revocation and the answer (409, `Conflict<MessageResponse>`; `LostUserSaveTests`).
  `/logout-all` is the exception: it revokes and audits whatever became of the stamp, since a user validator that refuses
  the account would otherwise keep its refresh tokens alive for good, and answers 409 without a new stamp, because the
  provider's cookie then stays signed in.
  `LostWriteRepeatingUsers` (the registered `UserManager`) repeats a write that is right whatever the other request
  changed, each time on the account read in a new scope, at most five times: the new security stamp and a wrong guess's
  count toward lockout (`SignInManager`'s own counting too, so guesses that overlap get no more tries), and a role given
  to an account (the User role of one just created above all: nobody gives it later). After a repeat that succeeds it reloads the caller's
  account in the caller's own context, so a token made from it works and it can be saved again; what the caller changed on
  it without saving is gone. A lost role save leaves neither the
  role nor the user tracked (`HashedRecoveryCodesUserStore`), so the same context can save the invitation. Its `FindByEmailAsync`
  finds no account for an address with a NUL, which PostgreSQL refuses in a parameter. `/2fa/enable` saves
  the recovery codes before it turns 2FA on, `/2fa/disable` turns it off and replaces the key in one save, so neither
  stops halfway. Ignored on purpose: a lost reset of the failed-access count (it stays, the stricter side).
  A new account and its first role are one save (`NewAccounts.CreateInRoleAsync`: registration, an invitation, the seeded
  administrator), so no failure leaves an account without its role; an account that already has `AdminEmail` never gets the
  role (anyone may have registered it). The seed runs up to five times, each in a scope of its own: of two instances that
  start together, the one whose save loses goes on with what the other stored (event 49, a warning).
- **What follows a saved change isn't cancelled:** `RevokeSessionsAsync` and the permission cache's eviction after it take
  no request token, so a client that leaves after a password, two-factor, role or "sign out everywhere" save doesn't keep
  the old sessions alive (`AbortedRequestTests`).
- **Password change and "sign out everywhere"** revoke every token and authorization of the user and renew the security
  stamp; the cookie's stamp is checked on every use (`ValidationInterval = 0`), so the provider session ends at once.
  Issued access tokens stay valid until they expire. A wrong current password counts toward lockout and a locked
  account's password doesn't change, as on the sign-in page: a stolen access token mustn't guess more often (R-087).
- **One set of sign-in rules** (D-090 (2), D-092): `SignInFlow` (internal, scoped) holds every rule of the password and
  code steps; the HTML pages (`LoginPage`) and the JSON endpoints (`SessionEndpoints`, `/api/v1/auth/session/*`) only
  read input and render its outcome. Never add a sign-in rule to a caller. The JSON endpoints open the cookie session
  and never return a token; they need the antiforgery token in `X-XSRF-TOKEN`, answer no cross-origin request and take
  local return URLs only (`LocalUrlAttribute`).
- **A project's own screens** (D-091 (3), D-095 (2)): `Identity:SignIn:LoginPath` (the cookie's login path, so where
  `/connect/authorize` sends a signed-out browser) and `Identity:SignIn:InvitationPath` (the invitation link's target)
  are paths of this host only (`IdentitySignInOptions.IsLocalPath`); anything else stops the host.
  `Identity:SignIn:AllowRegistration` (default `true`, S-7, D-102 (3)) false leaves `POST /api/v1/auth/register`
  unmapped (`MapCoreIdentityServer` reads it from the validated options once the container is built); `confirm-email`
  and `resend-confirmation-email` stay mapped for the accounts registered before. There is no HTML registration page.
- **Password reset with a code** (D-091 (4), D-095 (5)): `PasswordResetCodes` keeps 8 random digits as a
  `PasswordHasher` hash with expiry (15 min) and tries (5) in a user token; a run of 100 wrong codes (another user token)
  blocks codes until `SignInFlow` signs the user in or the link reset succeeds, and both clear it (`ExecuteDelete`, so a
  concurrent write of the account can't keep the run). A wrong code never
  counts toward lockout. A try is counted on the code and in the account's run in one save (both tokens, the user's
  concurrency stamp) before its code is compared, and only a counted try is compared; a request whose count loses to a
  concurrent write (another guess, a new code) isn't compared and ends the code (`ExecuteDelete`, apart from the change
  tracker that still holds the lost save), so racing guesses never get more tries, on the code or the account, than
  sequential ones (V8-2, V8-9). An expired or used-up code, and the code of a fifth wrong try, end only while the
  token still holds the value that request read or counted, so a code a concurrent `/forgot` issued stays; a lost
  count ends whichever code is there. A right code gives both counts back, also when its reset then fails (a rejected
  password, a password save lost to a concurrent write): after a lost save by a conditional `ExecuteUpdate` of each
  token that still holds this request's count, since the tracked user's stamp is stale then (R-139).
  The code is used up with the user's concurrency stamp before the password changes through `ResetPasswordAsync`, both
  in one transaction (inside the execution strategy), so a reset that fails leaves the code usable (V8-6). A retrying
  strategy's replay of that transaction fails on the stamp (Identity's saves accept their changes), the safe side (R-139).
  Every address gets the same `202` from `/password/forgot`; a code whose save fails (a concurrent write of the
  account, or any store error) isn't emailed (`IssueAsync` returns null) and is logged with the store's error codes
  (event 47, the account's id, no address; V10-3). Both endpoints cost every address one hash of the codes'
  hasher (Identity's defaults, not the host's 600,000; a keyed singleton only so a test can count it,
  `PasswordResetCodes.HasherKey`): an address without a code hashes a throwaway one (`IssueToNobody`) or checks the
  dummy (`DummyPasswordHash.CheckCode`), and so does every refusal before the comparison (V8-3). The code's save on `/forgot` is the one difference left.
- **Invitations** (D-091 (5), D-095): `AccountInvitations` (public, internal constructor) stores the SHA-256 of a 256-bit
  token in `invitations`, 7 days, accepted once by a conditional update after the password policy passes, which checks the end again (an
  invitation that expires while the policy runs is `invitation.expired`, its password not set); the update, the password and the
  confirmation commit in one transaction, so a failed password step leaves the invitation unused (V8-6). A confirmed
  account's invitation sets no password (`invitation.account_exists`), so an invitation can't take an account over.
  `InviteAsync` returns a `Result<Guid>` (`invitation.invalid_email`, `invitation.address_taken`); an account a
  concurrent request created first is invited, its lost insert reported by the user store as a duplicate (V8-5).
  The overload with `tenantName` puts that name, never the tenant's id, in the email (`AccountEmail.TenantName`): encoded in
  the body, not in the subject, no control characters (`invitation.invalid_tenant_name`), not stored.
  The audit event (`invitation_created`) names the invited account and the inviter, the signed-in caller
  (`ICurrentUser`, none outside a request), like a role change does (S-5).
  `CreateAccountAsync` (D-111 (2)) opens the same passwordless, unconfirmed account without an invitation row or an email,
  through the same private `FindOrCreateAsync` (one race handling), and returns an existing account's id unchanged. It adds
  `invitation.invalid_display_name` (registration's limit, `ApplicationUser.MaxDisplayNameLength`, and no NUL) and the audit event
  `account_created`, only for the call that added the account; `InviteAsync` writes `invitation_created` alone. To the
  anonymous endpoints the account is an invited one: S-1 and S-2 above hold by "no password and unconfirmed", never by an
  invitation row, so don't make those checks look for one (`AccountCreationTests`).
  The token travels in request bodies, never in a path (request logs). The add-on doesn't know tenants: the product adds
  the membership with the returned `sub` (D-076 (2)).

## Adding an account endpoint

- JSON API: map it in `AccountEndpoints` under `/api/v1/auth` (the `strict` rate limit). The handler returns typed
  results (`Results<Ok<T>, ValidationProblem, UnauthorizedHttpResult>`, ...), with named internal records for bodies
  (`MessageResponse`), not anonymous objects: the union is the OpenAPI contract. `/connect/*` and `/account/*` stay
  `IResult` (protocol and HTML, excluded from the document). `.AllowAnonymous()` only for
  pre-sign-in endpoints (register, confirm-email, resend-confirmation-email); everything else `.RequireAuthorization()` or
  `.RequirePermission(IdentityPermissions.X)`. Put the validated body in `AccountRequests.cs` and list it in
  `PublicAPI.Unshipped.txt`.
- Add the endpoint to the Api host's `ModuleRegistrationTests` and, when it validates, `ValidationTests`.

## Production checklist

- `Jwt:Authority` is the host's public https URL; the signing and encryption certificates are added by the host.
- A real `IEmailSender` is registered (`LoggingEmailSender` writes confirmation links to the log: Development only;
  `EmailSenderStartupCheck` stops the host otherwise).
- A Data Protection key store the host chose (`PersistKeysTo*`, which sets `KeyManagementOptions.XmlRepository`): the
  cookies, antiforgery tokens and confirmation links depend on it. Outside Development `ValidateOnStart` stops the host
  without one (D-036 (6)); the framework's fallback (user profile or memory) doesn't survive a replaced container.
- Client secrets and the seed administrator's password come from user secrets or the environment, never appsettings.
  A client secret has at least 32 characters (generated; RFC 6749 §10.10), or the host doesn't start.
- Redirect and post-logout URIs use https; outside Development the host doesn't start with a plain-http one, except on
  a loopback IP address for a native app (RFC 8252 §7.3; `localhost` is refused, §8.3).
- TLS at the edge; OpenIddict refuses plain HTTP.
