# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.4.0] - 2026-12-26

### Added

- Multi-tenancy: `TenantDirectory.MemberAsync(tenant, subject, ct)` returns one member with the roles held in the tenant,
  whatever its status, without reading everyone; null for somebody who isn't a member and for an unknown tenant. It checks
  no permission: the calling endpoint does.
- Identity provider: the seeded roles' names are public constants, `IdentityRoles.Administrator` and `IdentityRoles.User`.
- `Entity.RemoveDomainEvents(events)` forgets the given events and keeps the others.
- `app.UseCoreProbes()` answers an orchestrator's probes outside Development: `/health` (readiness) and `/alive`
  (liveness), without signing in, on the management port `HealthChecks:ProbePort` only. Without the setting, the
  default, it does nothing. Call it before `UseCoreWeb`, and let the host listen on the port too. The template uses it
  in place of its own `HealthCheckProbeOptions`; a project generated earlier keeps working as it is.
- Identity provider: `AccountInvitations.InviteAsync(email, tenantName, ct)` names the tenant in the invitation email,
  encoded; a sender with its own text reads `AccountEmail.TenantName`. The name is not stored and the email never
  carries the tenant's id. A name over 200 characters or with a control character is refused
  (`invitation.invalid_tenant_name`) and nobody is invited. `InviteAsync(email, ct)` works as before.

### Changed

- **Behaviour change:** `AddCoreDefaults` no longer retries a POST or a PATCH of any `HttpClient`. The standard
  resilience handler repeated them after a timeout or a 5xx too, so a mail or payment API that accepted a request but
  answered slowly got it twice. GET, PUT, DELETE and the other methods are retried as before; the timeouts and the circuit
  breaker still cover every method. For a client whose API recognizes a repeated request (an idempotency key), replace
  the handler: `services.AddHttpClient("payments").ConfigureAdditionalHttpMessageHandlers((handlers, _) =>
  handlers.Remove(handlers.OfType<ResilienceHandler>().Single())).AddStandardResilienceHandler()`.
- OpenTelemetry: `OTEL_SERVICE_NAME` and `OTEL_RESOURCE_ATTRIBUTES` win over the `service.name` and `service.version` that
  `AddCoreObservability` sets, which overrode them. A host that has them set reports under those names from now on.
- Outbox dispatcher: a module context whose pass fails (an unreachable database, a missing table) is tried again after
  10, 20, 40 and then every 60 seconds instead of every 5, with one error log per try (event 23, which now names the
  wait). Its first pass that succeeds brings the 5 seconds back; the other modules keep theirs. A failed deletion of the
  expired messages is a warning of its own (event 24) and delays nothing.
- `Serilog.Sinks.Console` 6.1.2 and `Serilog.Sinks.Seq` 9.2.0, the sinks `BMD.NovaCore.Serilog` brings.
- Template: the generated test project uses xUnit v3 4.0.4.
- Template: the generated host logs EF Core from Warning up. At Information every SQL statement was logged and exported,
  the outbox's queries every five seconds included. In an existing project add
  `"Microsoft.EntityFrameworkCore": "Warning"` to `Logging:LogLevel`.
- Template: the generated CI also runs every Monday, so an advisory published between two pushes fails it.
- Template: the generated Dependabot configuration also updates the NuGet packages, weekly and 7 days after a release:
  the `BMD.NovaCore.*` packages together, the minor and patch updates of the others in two groups.
- Template: the generated .NET tool manifest is `.config/dotnet-tools.json` instead of `dotnet-tools.json` in the root.
  Dependabot finds the tools (`dotnet-ef`, `nuget-license`) only there; move the file in an existing project to get their
  updates. The `dotnet tool` commands stay the same.
- OpenTelemetry packages 1.22.0 (`BMD.NovaCore.OpenTelemetry`).
- **Behaviour change:** `AddModuleDbContext` adds `AuditableEntityInterceptor` to every module context itself, as it
  does the outbox and tenant isolation: a module that forgot the line saved its rows with empty stamps and no error.
  Remove `options.AddInterceptors(services.GetRequiredService<AuditableEntityInterceptor>())` from the modules; one
  that keeps it still has the interceptor once. A context that left it out on purpose gets its `IAuditableEntity` rows
  stamped from now on. A host without an `ICurrentUser` (a worker) stamps `system` instead of failing.
- A module database's health check fails after five seconds without an answer. It waited for the connection's own
  timeout and its retries, which held up a probe.

### Fixed

- Identity provider: an email send that never finishes no longer holds up every later account email until a restart. Each
  `IEmailSender` call gets one minute: then its token is cancelled, the failure is logged (event 32) and the next email
  goes, also when the sender ignores the token.
- Identity provider: a role given to an account is no longer lost to a concurrent write of the account. The save is
  repeated, up to five times, so giving a role from the admin API no longer answers 400 for it. After a repeated save
  (`UserManager.AddToRoleAsync`, `UpdateSecurityStampAsync`, `AccessFailedAsync`) the passed account has the stored
  values, so a token made from it works and it can be saved again.
- Identity provider: a new account and its first role are saved together: the `User` role of a registered or invited
  account, the seeded administrator's role. A failure between the two left an account without the role for good (a later
  start skipped the administrator, logged as created), and `InviteAsync` threw. An account that already uses
  `Identity:Seed:AdminEmail` still gets no role.
- Identity provider: a client that leaves right after its change is saved no longer keeps the old sessions alive. The
  revocation after a password change or reset, turning two-factor authentication on or off, `/logout-all` and a role
  change now runs to its end.
- Tenant deletion: a tenant entity whose abstract root is mapped with `UseTpcMappingStrategy()` fails the deletion, as a TPT
  one does. It was skipped, so its rows stayed in the database although `TenantDirectory.DeleteAsync` reported success.
- Reference modules: a payment whose amount (price times quantity) the `decimal(18,2)` column can't hold is a 400
  (`payment.amount_too_large`) instead of a 500 on SQL Server.
- Reference modules: the `Location` of a created payment, `GET /api/v1/payments/{id}`, exists; it was a 404, so a caller
  could read the outcome only from the list. Somebody else's payment is a 404 without `payments:read-all`.
- Reference modules: `GET /api/v1/products?search=` takes `%`, `_` and `[` as text, not as wildcards.
- Reference modules: products with the same name and payments of the same moment keep one order, so a page no longer
  repeats or skips one.
- Identity provider: a save of the account that loses to a concurrent write of it is no longer answered as a success.
  Removing a role, `/2fa/setup`, `/2fa/enable` and `/2fa/disable` answer 409 with nothing changed, audited or revoked,
  and two-factor authentication never turns on without its recovery codes. `/logout-all` renews a lost security stamp
  again, up to five times, so a provider cookie no longer survives it; still without a new stamp it revokes the refresh
  tokens as before and answers 409.
- Identity provider: wrong passwords and codes that overlap all count toward lockout. A count lost to a concurrent write
  of the account was dropped, so parallel guesses fit more than five tries before the account locked.
- Outbox: an entity that is detached after a failed save no longer leaves its events behind. The next save of something
  else on the same context wrote them, so handlers ran for an entity that was never saved.
- Auditing: a save that adds, changes or removes only an owned entity (`OwnsOne`, `OwnsMany`, nested ones too) now stamps
  the owner's `ModifiedAtUtc` and `ModifiedBy`. They kept the values of the last change of the owner's own columns.
- Outbox dispatcher: on PostgreSQL a handler's exception whose message held a NUL or half a surrogate pair (also one the
  2000-character cut left) couldn't be recorded, so its message was tried forever and blocked every later one of the
  module. The recorded text now drops NULs and replaces lone halves with U+FFFD.
- A NUL character in a request is no longer a 500 on PostgreSQL, which can't store or look up one. Reference modules and
  the template: a name, description or title with one is a 400, and a product search for one finds nothing. Identity
  provider: a display name or a role to assign with one is a 400, `AccountInvitations.CreateAccountAsync` answers
  `invitation.invalid_display_name`, an email address with one belongs to no account, and an authorization or sign-out
  request with one is `invalid_request`. The OpenAPI document shows the new patterns.
- `new PaginationRequest()` and `default(PaginationRequest)` are page 1 of the default size, as documented, and equal to
  `new PaginationRequest(1)`. Both had page and size 0, so the query returned an empty page.
- Multi-tenancy: two simultaneous `TenantDirectory.AddMemberAsync` calls for the same new member both succeed, and the
  member keeps the later call's roles. The second one threw `DbUpdateException`.
- Multi-tenancy: `TenantDirectory.RemoveMemberAsync` drops the person's cached access also when it answers
  `tenant.member_not_found`. A removal that was saved but whose answer got lost, or whose caller had left, kept that
  access until `Cache:PermissionExpiration` passed, however often the call was repeated.
- Multi-tenancy: `TenantDirectory.ClosedBeforeAsync` takes a cutoff in any offset on PostgreSQL. One whose offset wasn't
  zero threw `ArgumentException`.
- Tenant isolation: a save that adds, changes or removes only an owned entity (`OwnsOne`, `OwnsMany`, nested ones too) of
  another tenant's row, or of any tenant's row in a scope without a tenant, is refused like a change of the row itself.
  It was saved without an error when the row had been read across tenants.
- Tenant isolation: a detached copy (`Attach`, `Update`) can no longer change what another tenant's row owns in a table of
  its own (`OwnsMany`, or `OwnsOne` with `ToTable`), nor that row's columns in a second table (`UseTptMappingStrategy`,
  `SplitToTable`). It could when it claimed the scope's tenant for the row, or put the other tenant's owned item under a
  row of its own: these tables' statements named no tenant. The save fails with `DbUpdateConcurrencyException`, as it
  already did for the row's own columns. A save that changes only such an owned entity now also updates its owner's row (the
  tenant, to the same value), or looks the owner up first when the tenant is part of a key. The owner's key on an owned
  type with a key of its own is a concurrency token; no migration.
- Tenant isolation: a tenant entity whose model configures a query filter of its own under the tenant filter's name
  (`TenantQueryFilter.Name`) fails the model, as intended. The tenant filter silently replaced it, so the module's rule was
  lost; tenants stayed isolated.
- OpenAPI document: two different types whose schema names came out the same (`CreateTodoRequest` and
  `CreateTodo.Request`, or types of two namespaces) no longer share one schema, which documented an operation with the
  other's body: the first keeps the name, the next one gets a number (`CreateTodoRequest2`). A type nested in a generic
  type has a valid schema name (no backtick). Other names don't change, and all JSON Patch documents still share one schema.
- OpenAPI document: an integer parameter with a route constraint (`{id:int}`) shows its type's range, and a `[Range]`
  wider than the type no longer hides it.
- OpenAPI document: a `[Required]` string with a `[RegularExpression]` shows both rules (`[Required]`'s in `allOf`), and a
  `[Required]` value of another type (`char`, `Uri`) no longer gets a string's rules, which the validation doesn't apply.
- Template: of two requests that complete the same todo at once, the later one is a 409 (`todo.already_completed`) instead
  of a second 204. `Todo.IsCompleted` is a concurrency token; no schema change.
- Outbox: an event an entity raises while its save runs (from another interceptor, say) is no longer dropped. The save
  took every event out of the entity, also one it had not written; that one is written by the next save now.
- Multi-tenancy: deleting a tenant deletes its outbox messages in every module first. A message still waiting in one
  module could run its handler after another module's rows were gone and write rows of the deleted tenant there.
- Multi-tenancy: `TenantDirectory` refuses a tenant name or a new member with a NUL character on every database
  (PostgreSQL failed the statement), and answers a question about such a subject like one about a stranger.
- Identity provider: two administrators whose role is removed at the same moment no longer both lose it. Each request
  saw the other one still there, so nobody was left who could give the role again.
- Identity provider: of two registrations of one new address at the same moment, neither password is kept; the mailbox
  gets the link that sets one, as after a second registration. The confirmation link activated whichever password was
  stored first. A second registration also removes the first password when its save loses to another write of the
  account.
- Identity provider: two instances that start together on an empty store both start. The one whose save lost to the
  other stopped with an exception; it now takes what the other stored (event 49, a warning).
- Identity provider: the page that sets the password of an account registered twice saves the password and the
  confirmation together. A failure between the two left a password with an unconfirmed address, and the link no longer
  worked.

## [0.3.0] - 2026-12-24

### Added

- Multi-tenancy: `TenantDirectory.MembersAsync(tenant)` lists a tenant's members with their roles (`tenant.not_found` for
  an unknown one), `MembershipsOfAsync(subject)` every membership of a person with the tenant's `TenantStatus`, suspended
  and closed tenants included (`TenantsOfAsync` still returns active ones only; a rule such as "belongs to no other
  tenant" needs the new one), and `RenameAsync(tenant, name)` changes a tenant's name under the rules of `CreateAsync`
  (`tenant.deleting` once its deletion has started). New records `TenantMember` and `TenantMembershipDetails`. They check
  no permission: the calling endpoint does. No migration.
- Identity provider: `AccountInvitations.CreateAccountAsync(email, displayName, ct)` opens a passwordless, unconfirmed account
  without an invitation or an email and returns its id; an address that has an account gets that account's id, unchanged.
  Errors are `InviteAsync`'s plus `invitation.invalid_display_name` (over 128 characters). A new account is audited as
  `SECURITY account_created` (event 48). `InviteAsync` works as before and invites such an account later.
- Identity provider: `IEmailSender.SendAsync(AccountEmail, CancellationToken)` hands a sender the email's kind
  (`AccountEmailKind`) and its link or code apart from the text, so a project writes its own emails without comparing
  subjects or parsing the HTML. It has a default body: an existing sender compiles unchanged and gets the same email. A
  sender that wraps another implements both members.
- Identity provider: `POST /api/v1/auth/session/logout` signs a browser out of the provider from a project's own screen
  (antiforgery token in `X-XSRF-TOKEN`, no CORS, 204 without a session too). It revokes no token: revoke the refresh token
  at `/connect/revoke`; `/api/v1/auth/logout-all` signs out everywhere.
- Every 429 carries `Retry-After` in whole seconds: the rate limiter's when its lease reports a time (the core's fixed
  windows report their whole length), and the email limit's per address (`account.too_many_emails`), which tells what is
  left of that address's window. The CORS policy exposes the header. A host's own `RateLimiterOptions.OnRejected` replaces
  the core's and writes the header itself.

## [0.2.1] - 2026-12-24

Not published on its own: its changes shipped in 0.3.0.

### Changed

- The packages are published to nuget.org, so installing them needs no token. 0.2.0's library packages go there
  unchanged, the same files the release built; earlier versions and the 0.2.0 template stay on GitHub Packages only.
  New releases are no longer pushed to GitHub Packages.
- Template: the generated `nuget.config` has nuget.org as its only source, and the generated CI needs no
  `NOVACORE_PACKAGES_TOKEN` secret.
- Repository: package validation downloads its baseline from nuget.org, so its CI job needs no token and also runs for
  Dependabot and forks.

### Security

- OpenIddict 7.8.0 → 7.10.1 (GHSA-46m5-h4wg-43f6, GHSA-7rcv-637m-gmc3, both medium): two races let a token stay usable
  while its chain was being revoked. **Behaviour change:** reusing a redeemed authorization code, or a redeemed refresh
  token after the 30-second leeway, now revokes the authorization as well as its tokens, so the client has to start a
  new authorization flow. Of two overlapping refreshes with the same token, one can get `invalid_grant`; within the
  leeway the session goes on, so a client should not refresh in parallel. No migration is needed.
- The December .NET servicing release: Microsoft packages 10.0.15 → 10.0.16 (CVE-2026-128145, CVE-2026-133289, both
  high, denial of service), the SDK 10.0.404 → 10.0.405, the template's too. `BMD.NovaCore.AspNetCore` references
  `Microsoft.Bcl.Cryptography` 10.0.16 directly: JwtBearer's `Microsoft.IdentityModel.Tokens` still depends on 10.0.2.
  Hosts should run on the 10.0.16 runtime.

## [0.2.0] - 2026-11-28

### Added

- Identity provider: `Identity:SignIn:AllowRegistration` (default `true`). False, `POST /api/v1/auth/register` isn't
  mapped and accounts come by invitation or from the admin API; email confirmation and resending the link stay.
- Identity provider: a headless sign-in surface for a project's own screens, next to the HTML pages, which stay as the
  fallback. `Identity:SignIn:LoginPath` sends a signed-out browser from `/connect/authorize` to the project's screen
  (a path on this host only, or the host doesn't start). The screen signs in with `GET /api/v1/auth/session/antiforgery`,
  `POST /api/v1/auth/session/login` and `POST /api/v1/auth/session/login/2fa` (the antiforgery token in the
  `X-XSRF-TOKEN` header, no CORS, local return URLs only); they open the provider's session cookie and never return a
  token. Failures carry a stable `code` (`account.invalid_credentials`, `account.email_not_confirmed`, ...).
- Identity provider: password reset with an emailed 8-digit code, `POST /api/v1/auth/password/forgot` and
  `POST /api/v1/auth/password/reset`: 15 minutes, once, 5 wrong tries per code, and codes stop after 100 wrong ones in
  a row until the owner signs in. A wrong code doesn't count toward lockout; a reset ends every session.
- Identity provider: account invitations. `AccountInvitations.InviteAsync(email)` (for a product's own endpoint) and
  `POST /api/v1/admin/invitations` (the new `identity:invitations:create` permission) email a single-use, 7-day link to
  `Identity:SignIn:InvitationPath` (default `/accept-invitation`); `POST /api/v1/auth/invitations/status` and `/accept`
  read and accept it. An invitation never sets the password of a confirmed account. `InviteAsync` returns a
  `Result<Guid>`: an address that can't be a user name is `invitation.invalid_email` (400), one another account holds as
  its user name `invitation.address_taken` (409); two invitations racing to create one account both invite it. **Upgrade:** a new `invitations`
  table in the `identity` schema; add the migration to the host's identity store (the template's sets have it).
- Repository: the DAST scan's client (`dast`, client credentials, the read permissions `catalog:products:read`,
  `payments:read`, `identity:users:read`, `identity:roles:read`) is defined only in `eng/dast/dast.env`, the DAST run's
  configuration; its secret is generated for each run. No committed appsettings file holds it (`DastClientTests`).
- Repository: a DAST workflow (`dast.yml`, weekly and on demand). It starts a throwaway Api in Development on the runner
  (a SQL Server container, the development certificate) and runs `eng/dast.sh`: Schemathesis 4.33.1 on the OpenAPI
  document and on `eng/dast/protocol-openapi.yaml` (`/connect/*` and `/account/*`, which the document leaves out), ZAP
  2.17.0's API scan on the document and its baseline scan on the sign-in page, images pinned by digest. A report for
  now: findings don't fail the job, a scan that can't run does; the reports and the host's log are an artifact.

### Changed

- OpenAPI: every operation that isn't anonymous documents its 401, and one that names a permission, tenant, policy or
  roles its 403, both as `application/problem+json` (what the authorization gate answers).
- OpenAPI: `GET /api/v1/auth/confirm-email` documents both bodies of its 400: the message for a refused token and the
  ProblemDetails for a query value the framework can't bind.
- OpenAPI: request schemas carry their validation limits (`maxLength`, `minLength`, `minimum`, `exclusiveMinimum`): the
  request records' DataAnnotations target their properties (`[property: Required, MaxLength(200)]`), the only place the
  document reads them. The template's `CreateTodo` does the same.
- OpenAPI: a type nested in a public type has a schema named with its declaring types (`CreatePaymentRequest`,
  `CreateProductResponse`, ...). The features' nested `Request` and `Response` records used to share one `Request` and
  one `Response` schema, so `POST /api/v1/payments` was documented with the product's body. Other schemas keep their
  names.
- Security headers: the Content-Security-Policy adds `base-uri 'none'`, which `default-src` doesn't cover. No
  `form-action`: Chrome applies it to the redirects after a sign-in form's post too.
- Identity provider: the sign-in rules moved into one internal service shared by the HTML pages and the JSON
  endpoints; behaviour is unchanged. The antiforgery header name is `X-XSRF-TOKEN` (the HTML forms keep their field).
- Identity provider: a user's role permissions are resolved in one query, whatever the number of roles (two per role
  before). The `/connect/*` endpoints pass the request's cancellation token to the store, so an aborted request
  stops its database work.
- Dependencies: OpenIddict 7.8.0; Scalar.AspNetCore 2.18.7; ASP.NET Core and EF Core packages (and the `dotnet-ef`
  tool) 10.0.15, `Microsoft.Extensions.Caching.Hybrid` and `Microsoft.Extensions.Http.Resilience` 10.11.1; OpenTelemetry
  1.20.1; CsCheck 5.0.1 (tests). The template pins the same EF Core, Mvc.Testing, `System.Security.Cryptography.Pkcs`
  and `dotnet-ef` versions. Development compose images: Jaeger 2.22.0, Seq 2026.1.17526, Keycloak 26.8.2-1,
  PostgreSQL 18.6 (also the test image). CI: `github/codeql-action` 4.39.4, `actions/setup-dotnet` 6.1.0.
- Catalog: `GET /api/v1/products?includeInactive=true` lists the inactive products only for a caller with
  `catalog:products:update`; a caller who can only read gets the active ones, still with 200.

### Fixed

- Identity provider: every 429 `account.too_many_emails` carries its own request's `instance` and `traceId`; they
  shared one problem object, so a later refusal showed the first refused request's path and trace.
- Identity provider: the client seed writes a redirect or post-logout address whose spelling changed but which `Uri`
  calls equal (`https://a/cb` and `https://a:443/cb`). OpenIddict compares the stored text, so the seed kept the old
  spelling and the client's new one was refused.
- Template and repository: the SDK is 10.0.404 (`global.json`).
- Template: the host reads `HealthChecks:ProbePort` through validated options (`HealthCheckProbeOptions`,
  `ValidateOnStart`) instead of `Configuration.GetValue`, as the repository's options rule asks. A value that isn't a
  port (1–65535) stops the host at startup; empty still maps none.
- Catalog: `PUT` and `DELETE /api/v1/products/{id}` answer 404 `product.not_found` instead of 409
  `product.concurrency_conflict` when the product was deleted after it was read. A `DELETE` that connection resiliency
  replays after its first attempt was applied gets 404 too.
- `OutboxInterceptor` clears an entity's domain events only after the save that writes them succeeds. A failed save
  used to clear them anyway, so an entity added to a new context for a retry saved without its events; now it keeps
  them, and a retry on the same context writes each event once.
- `AddCoreObservability` (`NovaCore.OpenTelemetry`) no longer reports the add-on's own version as the resource's
  `service.version`. The new overload `AddCoreObservability(Assembly applicationAssembly)` reports the application's
  (that assembly's informational version, else its assembly version); without it no version is reported.
  **Upgrade:** call `builder.AddCoreObservability(typeof(Program).Assembly)` in the host (the template does).
- Identity provider: the startup seed no longer hashes a confidential client's secret again and rewrites the client on
  every start. A configured secret that still matches the stored hash keeps it, and a client whose fields all match is
  not written (instances starting together no longer race on its row); a changed secret or field is written as before.
- Identity provider: two requests creating an account with one address at the same time (registration or invitation)
  no longer answer 500: the user store reports the lost insert as a duplicate user name.
- A form body the framework can't read (a key or value over `FormOptions`' limits, more than 1024 values, a NUL
  character, multipart without a boundary) answers 400 instead of 500, on the identity provider's `/account/*` forms
  and on `/connect/*` alike: the core treats the form reader's `InvalidDataException` and
  `AntiforgeryValidationException` as the client's error (title "Bad Request", no detail, not logged).
- An `InvalidDataException` that isn't the form reader's (a corrupt Zip, GZip, Deflate, Brotli or Tar stream a module
  reads, a module's own parser) answers 500 and is logged again, instead of a silent 400. `UseCoreWeb` reports a form
  body the reader can't read as a `BadHttpRequestException` with 400 where the form is read, as Minimal API form
  binding does, so the unreadable-form answers above are unchanged. A host that calls `AddCoreInfrastructure` without
  `UseCoreWeb` gets a 500 for an unreadable form its own code reads.

### Security

- Identity provider: the anonymous endpoints that email an address (`POST /api/v1/auth/register`,
  `/resend-confirmation-email`, `/password/forgot` and the `/account/forgot-password` form) share a limit per recipient
  address, whatever the client's IP: `Identity:EmailLimit:PermitLimit` requests (default 5) per
  `Identity:EmailLimit:WindowSeconds` (default 3600), the address compared normalized. Over it they answer 429
  (`account.too_many_emails`) for every address alike, with or without an account, before anything is looked up, so a
  caller rotating client addresses can no longer flood one mailbox, keep replacing its owner's reset code or fill the
  email queue for it. The `/account/forgot-password` form checks the address like the JSON endpoints (an email
  address of at most 256 characters) before the limit counts it, and the limit refuses a longer one without keeping a
  count: a caller can no longer make it hold a count for every multi-megabyte value it posts.
- Rate limiting: an IPv6 client is counted by its /64 and an IPv4-mapped address (`::ffff:a.b.c.d`) as its IPv4
  address, in the global limit and the `"strict"` policy. A client could pick a new address in its /64 for every
  request and never reach either limit.
- Identity provider: registering an address that has an unconfirmed account with another password no longer leaves
  the first password waiting for the owner's confirmation click (pre-account hijacking). The account's password is
  removed, every confirmation link sent so far stops working, and the address gets a "Set your password" link to
  `/account/reset-password`, which sets the password and confirms the address in one step. The registration's answer
  is unchanged; registering again with the same password, or registering a confirmed address, changes nothing.
- Identity provider: `POST /api/v1/auth/resend-confirmation-email` no longer emails an account without a password (an
  invited one), and `GET /api/v1/auth/confirm-email` no longer confirms one: anyone could have a pending invitation's
  account confirmed without a password, which made the invitation unusable. Such an account is confirmed only by
  setting its password.
- Multi-tenancy: a tenant role (`MultiTenancy:Roles`) that lists one of the identity provider's own permissions
  (`identity:*`) stops the host at startup. A request that names its tenant holds the role's permissions on every
  endpoint, so with a tenant read from a header such a role made a tenant's owner an administrator of every account.
  **Upgrade:** remove `identity:*` permissions from the tenant roles.
- Identity provider: granting or removing a role that holds any `identity:*` permission now needs
  `identity:roles:manage`, as `Administrator` already did. With `identity:users:manage` alone a caller could give
  themselves a product's role holding `identity:roles:manage` and from there `Administrator`. Roles without
  `identity:*` permissions are granted with `identity:users:manage` as before.
- Identity provider: the audit event of a new invitation (`SECURITY invitation_created`) names the inviter too
  (`By=`, the signed-in caller's id, never an address), as a role change does. `AccountInvitations.InviteAsync` reads
  the caller itself; its signature is unchanged.

## [0.1.0] - 2026-10-27

The first stable version. Everything below is relative to 0.1.0-preview.1. Each library package's public API is now
recorded as shipped (`PublicAPI.Shipped.txt`), so a later change to it shows up in `PublicAPI.Unshipped.txt`.

### Security

- The repository is public. CI pins every GitHub Action to a full commit SHA, grants each job only the permissions it
  needs, keeps the checkout token off disk, and lints the workflows with actionlint and zizmor. It scans the whole git
  history for secrets (Betterleaks), runs CodeQL on the C# code and OpenSSF Scorecard on the repository, and checks
  that every package in the dependency graph is MIT or Apache-2.0 licensed.
- Releases build in a read-only job. A separate `publish` job in the `release` environment, which needs the owner's
  approval, signs SLSA build provenance for every package and pushes it. Each library package gets a CycloneDX SBOM.
- Restores use committed lock files in CI (`--locked-mode`), and the SDK is pinned exactly (`global.json`).
  Dependabot proposes NuGet, action, SDK and compose image updates after a 7-day cooldown.
- The compose services listen on 127.0.0.1 only and their images are pinned by digest.
- Identity provider: an authenticator code signs in (or enables or disables two-factor authentication) once. The code
  that enabled two-factor authentication no longer signs in, and two requests racing with one code let one in.
- Identity provider: two-factor recovery codes are stored as password hashes (PBKDF2), no longer as plain text.
  **Upgrade:** codes issued by an earlier version stop working; users get new ones from `POST /api/v1/auth/2fa/enable`,
  which also deletes the old plain-text ones.
  Delete the old plain-text codes with
  `DELETE FROM identity.AspNetUserTokens WHERE LoginProvider = '[AspNetUserStore]' AND Name = 'RecoveryCodes'`.
- Identity provider: the two-factor endpoints ask for the current password (ASVS 7.5.1). **Breaking:**
  `POST /api/v1/auth/2fa/setup` takes `{ password }`, `/2fa/enable` and `/2fa/disable` take `{ password, code }`. A wrong
  password or code counts toward lockout. `/2fa/enable` while two-factor authentication is on returns new recovery
  codes. Turning it on or off ends every session of the user (refresh tokens and authorizations).
- Identity provider: granting or removing the `Administrator` role needs `identity:roles:manage` on top of
  `identity:users:manage` (whose holder could otherwise make themselves an administrator), and the last administrator
  keeps the role (409); since two-factor authentication is required for the role, the last member with it does. A role
  change through the admin API takes effect on the user's next request and revokes their refresh tokens and
  authorizations.
- Identity provider: the `Administrator` role counts only for an account with two-factor authentication on. **Upgrade:**
  administrators sign in with their password and turn it on (`/api/v1/auth/2fa/setup`, then `/2fa/enable`) before the
  admin API answers them again.
- Identity provider: the User role's permissions come from `Identity:Seed:UserPermissions` instead of "every declared
  `:read` permission". The host doesn't start when the list names a permission no module declares or one of the
  provider's own (`identity:*`). **Upgrade:** list the permissions every registered account should get; seeding still
  adds missing ones and never removes one.
- Payments: a payment belongs to the caller who made it (`OwnerId`, the token's `sub`; migration `PaymentOwner`).
  `GET /api/v1/payments` lists the caller's own payments; the new `payments:read-all` permission lists everyone's.
  **Upgrade:** payments made before have no owner and are listed with `payments:read-all` only.
- Identity provider: the API accepts only `at+jwt` tokens from it (RFC 9068 §4), so no other JWT signed with its key
  passes for an access token. The core alone still accepts other providers' `JWT` tokens.
- Identity provider: `/connect/authorize` and the `/account` pages answer no cross-origin request (RFC 9700 §2.6); the
  token endpoint keeps CORS for single-page apps.
- Identity provider: outside Development the host doesn't start with a plain-http redirect or post-logout URI, except
  on a loopback IP address (`127.0.0.1`, `[::1]`) for a native app (RFC 8252 §7.3).
- Identity provider: a client secret (`Identity:Clients:n:ClientSecret`) has at least 32 characters, or the host doesn't
  start (RFC 6749 §10.10).
- Identity provider: refresh tokens expire seven days after the sign-in; a refresh no longer starts a new seven days, so
  a session ends at the latest a week after the password was entered.
- Identity provider: the two-factor cookies are always `Secure`, and the antiforgery cookie is `Secure` outside
  Development (it never was) and over https in Development.
- Identity provider: the security audit log names accounts by id only; `user_registered` and `login_failed` no longer
  carry a masked email address (`login_failed` has `User=` instead of `Email=`).
- Identity provider: passwords have at least 15 characters (was 12) and can't be one of 3,000 common ones (a list from
  SecLists, MIT, shipped in the package; compared ignoring case; NIST SP 800-63B-4). **Breaking** for registration, password
  change and reset; existing passwords keep working until they change.
- Identity provider: registration, the password reset form and resending the confirmation answer before the email is
  sent; a background service sends the queued emails through the host's `IEmailSender`. A slow mail server no longer
  shows in the response time, which revealed whether an address had an account (ASVS 6.3.8). A failed send is logged
  and no longer fails the request. Queued emails are kept in memory: one still queued when the process stops is lost,
  and when the queue is full (a stuck mail server) a new email is dropped and logged instead of holding the request.

### Added

- `HybridCache.RemovePermissionsAsync(subject)` (`NovaCore.AspNetCore`): drops the permissions cached for a subject, so
  a change takes effect on its next request instead of after `Cache:PermissionExpiration`.
- Tenant isolation in every module context. An entity that implements `ITenantEntity` (`NovaCore.Abstractions`,
  `Guid TenantId`) belongs to one tenant, and `AddModuleDbContext` isolates it with nothing for the module to do. A query
  reads only the rows of the scope's tenant (`TenantContext`, scoped), and none without one, not even rows whose tenant is
  the empty Guid (what a migration that adds the column gives existing rows): a named query filter,
  `TenantQueryFilter.Name`. A new row gets the scope's tenant. A save fails when it would add, change or delete another
  tenant's row, move a row to another tenant or write a tenant row without a tenant. `TenantId` is a concurrency token
  (no schema change), so an `UPDATE` or `DELETE` finds the row in its tenant only: a detached copy that names another
  tenant's row by its key and claims the scope's tenant changes nothing (`DbUpdateConcurrencyException`). `IgnoreQueryFilters()` without names
  fails on a context with tenant entities, so another filter is turned off by its name and the tenant filter stays on; a
  read across tenants turns it off by its name, explicitly. Work outside a request gives its scope a tenant with
  `TenantContext.Use(tenantId)`; a scope works in one tenant. A context without tenant entities is unaffected.
- `BMD.NovaCore.MultiTenancy`, an optional add-on: the tenants and their members, and which tenant a request works in.
  `builder.AddCoreMultiTenancy()` reads the tenant from the `tenant` route value (`/api/v1/tenants/{tenant}/...`; an
  overload reads it from anywhere else, such as a header), and the request works in it only when the caller (`sub`) is a
  member of it and it is active, decided on the server for every request and cached with the caller's permissions.
  Otherwise the request has no tenant: its tenant entities stay out of reach and `RequireTenant()` (an endpoint
  convention in `NovaCore.AspNetCore`) answers 403, the same for a tenant that doesn't exist. `TenantDirectory` opens
  tenants, adds members and suspends a tenant, which takes effect on this server's next request. The store is
  `MultiTenancyDbContext` (schema `tenancy`): the host registers it with `AddModuleDbContext` and keeps its migrations.
- `ITenantResolver` (`NovaCore.AspNetCore`): the core asks it which tenant a request names and whether the caller may
  work in it, while it resolves the caller's permissions; the add-on implements it. The cached permissions are kept
  per tenant too, and `HybridCache.RemoveTenantPermissionsAsync(tenantId)` drops a tenant's.
- Multi-tenancy add-on: a member holds roles in a tenant, and in a request that works in that tenant the permissions
  their roles grant there, on top of the identity provider's. The roles are the product's: `MultiTenancy:Roles:<role>`
  lists the permissions a role grants, and the host doesn't start when one is a permission no module declares; there is
  no built-in role. `TenantDirectory.AddMemberAsync` takes roles of that list (`tenant.unknown_role` otherwise),
  `RemoveMemberAsync` ends a membership, and `TenantsOfAsync` lists a subject's active tenants with their roles there,
  for a tenant picker. A change takes effect on the member's next request on this server.
- Outbox: a message keeps the tenant of the scope that saved it and the W3C trace context of the activity it was saved
  in (a request's, say). Its handlers run in that tenant (`TenantContext`), or in none when it was saved without one, and
  in a consumer span of their own, `process <event type>`, a child of the saving activity and linked to it.
  `AddCoreObservability` collects those spans (source `NovaCore.EntityFrameworkCore`). **Upgrade:** a module context with
  an outbox needs a migration for the two new nullable columns of `outbox_messages` (`TenantId`, `TraceParent`).
- Multi-tenancy add-on: the tenant life cycle. `TenantDirectory.CloseAsync` offboards a tenant (`TenantStatus.Closed`):
  its members lose access as with a suspension, its data is kept, and `ActivateAsync` reopens it, as it does a suspended
  one; a closed tenant can't be suspended (`tenant.closed`). `DeleteAsync` deletes a closed tenant (`tenant.not_closed`
  otherwise): its rows in every module context, the outbox messages its scopes saved, its memberships and the tenant.
  `ClosedBeforeAsync(cutoff)` lists the tenants closed before a time, for the product's own retention: NovaCore
  schedules no deletion. The add-on now references `NovaCore.EntityFrameworkCore`. `DeleteAsync` first claims the tenant
  with one conditional update (`TenantStatus.Deleting`), and every status change is conditional, so a reopening that
  races a deletion is either first (the deletion is refused) or refused (`tenant.deleting`); a deletion that failed half
  way leaves the tenant deleting, `ClosedBeforeAsync` lists it, and repeating the deletion finishes it.
- `TenantData` (`NovaCore.EntityFrameworkCore`): deletes a tenant's rows from every module context, a transaction per
  context, a dependent before its principal, and the tenant's outbox messages. A tenant entity EF Core can't bulk delete
  (TPT) fails the deletion with EF Core's own exception. The module's own query filters are off for the deletion (a row
  they hide, an archived one say, is the tenant's too); the tenant filter stays on.
- Template: `dotnet new novacore --multitenancy` (off by default) adds the multi-tenancy add-on to the generated host
  (`AddCoreMultiTenancy`, the tenant store's context and migrations, example `Editor` and `Viewer` roles in
  `MultiTenancy:Roles`) and makes the Todos module's todos tenant entities under `/api/v1/tenants/{tenant}/todos`
  (`RequireTenant()`, an index on the tenant and title). Its tests open tenants and members through `TenantDirectory`
  and show that another tenant's todos are out of reach. The template's Todos migrations carry the outbox's tenant and
  trace columns too; the smoke test builds all eight `--auth` × `--db` × `--multitenancy` projects.
- README: a multi-tenancy guide (tenant resolution, memberships and roles, isolation, work outside a request and reads
  across tenants, the outbox, the life cycle and deletion) and a row-level security example for SQL Server and
  PostgreSQL, a host's own backstop in the database (a connection interceptor that writes the scope's tenant to the
  session, and the policy in the host's migrations). Row-level security stays out of the packages.

### Changed

- `NovaCore.AspNetCore`: the core asks every registered `IPermissionResolver`, and the caller holds what any of them
  grants; before, the last registration answered alone. **Upgrade:** a host that registered its own resolver to replace
  the identity provider's now gets both; remove the registration it doesn't want.
- Template: the generated CI workflow pins its actions to commit SHAs, narrows its permissions and doesn't persist the
  checkout token. A `.github/dependabot.yml` keeps the pins up to date.
- Tests run on Microsoft.Testing.Platform with xUnit v3 4.0.2 (`global.json` `test.runner`); `Microsoft.NET.Test.Sdk`
  and `xunit.runner.visualstudio` are gone. Run one test with `dotnet test -- --filter-method "*.Class.Method"`.
- The Api's OpenAPI document is committed (`docs/openapi/v1.json`, kept current by a test) and CI fails on a breaking
  change against main's unless it is accepted in `eng/openapi-breaking-accepted.txt` (oasdiff).
- A weekly mutation testing run (Stryker.NET, `mutation.yml`) reports how many small changes to the core abstractions and
  the modules' domain code the tests catch. Those tests moved to a host-free project, `tests/NovaCore.Domain.Tests`.
- CI holds the line and branch coverage of the NovaCore assemblies to `eng/coverage-baseline.txt` (coverlet.MTP,
  ReportGenerator; `eng/check-coverage.sh`).
- Template: the generated test project runs on Microsoft.Testing.Platform with xUnit v3 4.0.2 too (`global.json`
  `test.runner`), without the VSTest packages.
- `PaginationRequest.Skip` no longer overflows for a very large page number (it wrapped around to another page's
  offset); a page past `int.MaxValue` rows skips `int.MaxValue` rows, an empty page.
- Identity provider: of two requests verifying a user's first authenticator code at the same time (enabling two-factor
  authentication twice at once), the one that loses is refused like a used code instead of failing with a 500.
- `NovaCore.EntityFrameworkCore`: the outbox dispatcher deletes the processed messages past the retention in SQL, on
  the `(ProcessedOnUtc, Id)` index, instead of comparing their age in memory. **Upgrade:** a project that runs its tests
  on SQLite stores `DateTimeOffset` as ticks there, as the template's `UtcTicksModelCustomizer` does: SQLite can't
  compare `DateTimeOffset`, and the sweep would fail (and log an error) on every pass.
- Catalog: a product's price must fit its `decimal(18,2)` column: at most 2 decimal places and 16 digits before the
  point, else 400. SQL Server rounded the rest away, so a price of 0.001 was stored as 0.00 and 10.005 as 10.01 while
  the API answered 201.
- The build runs every Security, Reliability, Performance and Usage analyzer rule (`AnalysisLevel<Category>=latest-all`),
  taint analysis included. `NovaCore.EntityFrameworkCore` calls `ConfigureAwait(false)`, as a library that doesn't depend
  on ASP.NET Core.
- Dead private members, values never read, unused parameters, unnecessary usings (in the packages) and excessive
  complexity or coupling (Microsoft's default code metric thresholds) fail the build. CI checks the formatting
  (`dotnet format --verify-no-changes`); `.editorconfig` no longer sets `end_of_line`, and `.gitattributes` checks text
  files out with the platform's line endings.
- The code under `src/` can't call the static clocks (`DateTime.UtcNow` and the like, except `DomainEvent`'s default),
  `Console`, `Environment.Exit`, `BuildServiceProvider` or an `HttpClient` constructor: BannedApiAnalyzers reports them
  (`src/BannedSymbols*.txt`).
- Meziantou.Analyzer runs in every project with its default severities (MA0048, MA0004 where CA2007 is off, and MA0051
  in migrations excepted). String comparisons and string-keyed collections say `Ordinal`; the identity provider's
  permission list (`GET /api/v1/admin/permissions`) is ordered by ordinal comparison instead of the server's culture.
- A weekly report (`unused-code.yml`, `eng/find-unused.sh`, Roslynator CLI) lists the internal and private types,
  fields, constants and events nothing references.
- Template: the generated project runs the same Security, Reliability, Performance and Usage rules, the dead-code
  rules and the code metric rules (CA2007, CA1812, and CA1506 in `Program.cs`, stay off: the project is ASP.NET Core
  application code). Its tests pass `Uri` objects to `HttpClient`.
- Template: the generated project checks the license of every package, transitive ones included
  (`eng/check-licenses.sh`, a CI step after restore): MIT or Apache-2.0, Microsoft packages whatever their license, and
  the exceptions the script names by their exact package IDs (`Polly.*` transitively, under
  `Microsoft.Extensions.Http.Resilience`).
- The license gate names a database provider and its driver as exceptions by their exact package IDs: here the
  PostgreSQL test layer's `Npgsql` and `Npgsql.EntityFrameworkCore.PostgreSQL` (PostgreSQL license).
- **Breaking:** the host chooses the database of every module context, in one place:
  `services.AddModuleDatabase((services, options) => options.UseSqlServer(...))` (`NovaCore.EntityFrameworkCore`). A
  module no longer chooses a provider: `AddModuleDbContext<TContext>(schema, configure)` takes the module's schema, keeps
  its migration history (`__EFMigrationsHistory`) there and applies `configure` (the module's interceptors) after the
  host's database. A later `AddModuleDatabase` replaces the earlier one; without one the host doesn't start.
  **Upgrade:** in each module, replace `options.UseSqlServer(connection, sql => sql.MigrationsHistoryTable(...)...)` with
  the schema argument, and call `AddModuleDatabase` once in `Program.cs` with the provider, the connection, the retry
  strategy and `MigrationsAssembly`. The existing databases need nothing: the history tables stay where they are.
- The provider-specific parts moved from the modules to the host: the modules' migrations
  (`src/Api/NovaCore.Api/{Catalog,Payments}/Migrations`, same migrations, namespaces after their folder) and the
  design-time factories. The modules reference no database provider (an architecture test checks it), and only the Api
  references `System.Security.Cryptography.Pkcs`. `dotnet ef` runs every context on the Api project:
  `--project src/Api/NovaCore.Api --startup-project src/Api/NovaCore.Api --context <Context>`.
- Template: the same. `TodosModule` chooses no database, `Program.cs` calls `AddModuleDatabase`, and the Todos
  migrations and design-time factory live in the Api project (`Todos/`), which references the provider and
  `Microsoft.EntityFrameworkCore.Design` with either `--auth`.
- The packages are tested on PostgreSQL too (Testcontainers, `postgres:18.4`): the startup migrations, the outbox
  (written with the change, delivered, retention), the payment list and the identity provider's sign-in run the same
  scenarios on SQL Server and PostgreSQL. The PostgreSQL migrations live in the test project; `docker-compose.yml` has
  an optional `postgres` service (`POSTGRES_PASSWORD` in `.env`).
- Template: `dotnet new novacore --db SqlServer|PostgreSql` (default `SqlServer`) chooses the database of the generated
  project: the provider package, `AddModuleDatabase` in `Program.cs`, the design-time database, the connection string,
  the migrations of each context and, for PostgreSQL, the license gate's named exception. The test project replaces the
  host's database with SQLite through `AddModuleDatabase`, whichever was chosen.
- **Breaking:** `AuditableEntityInterceptor` stamps `CreatedBy`/`ModifiedBy` with the caller's subject
  (`ICurrentUser.UserId`, the token's `sub`) instead of the user name, which the identity provider sets to the email
  address: a subject never changes, and it is a pseudonymous id rather than a name that identifies the person directly.
  Without a caller it is still `system`. Rows saved before keep the user name they were stamped with.
- The host doesn't start when an `IClaimsTransformation` other than NovaCore's is registered. ASP.NET Core runs only one:
  a project's registered after `AddCoreWeb` switched permission resolution off without an error (every protected
  endpoint 403, the token's own `permission` claims kept), one registered before it never ran. **Upgrade:** move what
  the transformation adds into an `IPermissionResolver`.

### Removed

- **Breaking:** `Result<T>` has no implicit conversions from `T` or `Error` any more. Their named alternates would have
  to be public static members of the generic `Result<T>` (CA2225), which CA1000 forbids. **Upgrade:** write
  `Result.Success(value)` and `Result.Failure<T>(error)` where a method returned a value or an `Error` as a `Result<T>`.

## [0.1.0-preview.1] - 2026-10-20

The first published version (GitHub Packages, `BMD.NovaCore.*`). Everything below is relative to the code the
repository started from.

### Added

- `BMD.NovaCore.Templates`, a template package (`src/Templates/NovaCore.Templates`): `dotnet new novacore` creates a
  solution that references the NovaCore packages of the template's own version instead of copying this repository. It
  has an API host, a sample `Todos` module (CRUD-style slices, permissions, validation, `Result` → ProblemDetails, its
  own schema, migrations and outbox), integration tests with an in-memory OpenID Connect issuer, a `nuget.config` that
  maps the NovaCore packages to their feed, `appsettings.json` with a production checklist, and a CI workflow that checks
  the migrations against the model and, on the default branch, builds a migration bundle per DbContext. `--auth BuiltIn`
  (default) runs the identity provider in the host; `--auth External` only validates an external provider's tokens.
  Outside Development the host can answer probes on a management port (`HealthChecks:ProbePort`).
- `eng/template-smoke.sh` packs every package into a local feed, creates a project from the template with each identity
  option, and builds, tests and checks its migrations the way a consumer would. CI runs it as the `template-smoke` job.
- `NovaCore.Identity.OpenIddict` prunes its store: at startup and every hour, OpenIddict's `PruneAsync` deletes the tokens
  that are expired, revoked or redeemed and the authorizations that are no longer valid and have no token left, once
  they are 14 days old (OpenIddict.Quartz's defaults; no new package). A failed pass is logged as an error and retried on
  the next one.
- Password reset in `NovaCore.Identity.OpenIddict`: the sign-in page links to `/account/forgot-password`, which emails a
  confirmed account a link to `/account/reset-password` (from `Jwt:Authority`, never the Host header). The new password
  is typed twice; the link works once and expires with the other Identity tokens (6 hours). A reset revokes every refresh
  token and authorization of the user and doesn't sign them in. Unknown and unconfirmed addresses get the same page and
  no email. Audited as `SECURITY password_reset_requested` and `password_reset`.
- The sign-in page's two-factor step also takes one of the recovery codes `/api/v1/auth/2fa/enable` returns, once each
  (until now they couldn't be used). A locked account can't sign in with one, and a wrong one counts toward lockout like
  a wrong authenticator code. A used code is audited as `SECURITY recovery_code_used` (Warning).
- `POST /api/v1/auth/resend-confirmation-email` (anonymous, `strict` rate limit) sends the confirmation link again to an
  account that isn't confirmed yet; every address gets the same answer.

- Reverse proxy support: `UseCoreWeb` applies `X-Forwarded-For` and `X-Forwarded-Proto` first, from the proxies and
  networks listed under `ForwardedHeaders:KnownProxies` and `ForwardedHeaders:KnownIPNetworks` only (validated on
  start). Behind a trusted proxy the rate limiter partitions by the real client and the request scheme is the client's,
  so cookies get their `Secure` flag. With no list, no caller's headers apply (the framework default).

- MIT `LICENSE` and this changelog.
- Architecture tests for the testable bans in `docs/plan/DECISIONS.md` (banned packages, module boundaries, repository
  and helper types, DI scope validation, domain types in endpoint signatures, TODO/FIXME in `src/`).
- GitHub Actions CI (`.github/workflows/ci.yml`): restore with NuGet audit, Release build, tests, EF Core
  pending-model-changes check for the three contexts, and a vulnerable-package check.
- NuGet package metadata for the four packable projects: MIT license expression, a shared package README
  (`src/PACKAGE.md`), repository URL, XML documentation, `.snupkg` symbol packages and package validation. Version
  `0.1.0` (`VersionPrefix`).
- XML documentation for every public member of `NovaCore.Core.Abstractions`, `NovaCore.Core.Infrastructure` and
  `NovaCore.Core.Web`.
- Public API tracking with `Microsoft.CodeAnalysis.PublicApiAnalyzers` (`PublicAPI.Shipped.txt`/`PublicAPI.Unshipped.txt`
  per package).
- Release workflow (`.github/workflows/release.yml`): on a `v*` tag matching `VersionPrefix`, packs and pushes to
  GitHub Packages.
- Architecture tests for the package map: the core packages depend on Microsoft packages only and point one way
  (Abstractions ← AspNetCore / EntityFrameworkCore, add-ons → AspNetCore), and nothing under `src/` scans assemblies
  to register services. Host wiring tests pin the module order and endpoints, the validation response of every
  validated request, permission-based 200/403 and the Scalar UI.
- `Directory.Build.targets` fails the build of a packable project that does not reference PublicApiAnalyzers.
- New add-on package `NovaCore.Identity.OpenIddict`: an OpenID Connect provider for the host, built on ASP.NET Core
  Identity and OpenIddict (Apache-2.0). `builder.AddCoreIdentityServer()` registers it. Its issuer is `Jwt:Authority`,
  so the core validates its signed JWT access tokens through discovery and the published keys like any other
  provider's. PKCE is required (S256 only). Access tokens live 15 minutes, refresh tokens 7 days. Keys are ephemeral in
  Development; elsewhere the host adds certificates with OpenIddict's API, and the host does not start without them.
  The host registers `IdentityServerDbContext` (`AddModuleDbContext`) and keeps its migrations.
  `app.MapCoreIdentityServer()` maps `/connect/authorize`, `/connect/token`, `/connect/revoke`, `/connect/endsession`
  and a plain sign-in page at `/account/login` (antiforgery-protected, local return URLs only). `max_age` and the
  `auth_time` claim count from the sign-in, not from the session cookie's last renewal. Clients come from
  `Identity:Clients` and are synced into the store when `Identity:Seed:SeedOnStartup` is true. Refresh tokens rotate;
  reusing a redeemed one after OpenIddict's 30-second leeway revokes every token of that authorization, and a refresh
  is refused once the user is gone, can't sign in or is locked out.
  Service clients (configured without redirect URIs, with a secret) get tokens with client credentials; their `sub`
  is the client id and they hold the `Permissions` configured for them.
  The Identity module's hardening carries over: PBKDF2 with 600,000 iterations, a length-first password policy (12
  characters, no composition rules), unique emails, lockout after five failures for 15 minutes, a confirmed email before
  sign-in, and one sign-in error for unknown accounts, wrong passwords and locked accounts. Sign-ins, lockouts, refreshes
  and sign-outs go to the log as `SECURITY` events with masked emails.
  Self-service registration and email confirmation (`/api/v1/auth/register`, `/api/v1/auth/confirm-email`) carry over
  too. The confirmation link now starts from `Jwt:Authority` instead of the request's Host header. Outside Development
  the host must register an `IEmailSender`; in Development emails go to the log.
  Authenticator-app two-factor authentication carries over: `/api/v1/auth/2fa/setup|enable|disable` for the signed-in
  caller, and a code step on the sign-in page. A wrong code now counts toward lockout like a wrong password. The
  authenticator app shows the host's application name.
  The session endpoints carry over too: `/api/v1/auth/me`, `/api/v1/auth/change-password` and
  `/api/v1/auth/logout-all`. The last two revoke every refresh token and authorization of the user and end the sign-in
  session at the provider immediately (the cookie's security stamp is checked on every use); issued access tokens stay
  valid until they expire. Signing out of a single session is the standard `/connect/revoke` and `/connect/endsession`.
  The admin API (`/api/v1/admin/users`, `/roles`, `/permissions`, role assignment) carries over with its `identity:*`
  permissions. When `Identity:Seed:SeedOnStartup` is true the store is seeded: the Administrator role with every
  declared permission, the User role with the business read permissions, the administrator from
  `Identity:Seed:AdminEmail`/`AdminPassword`, then the clients. A new registration gets the User role.
- **Breaking:** the Api host runs `NovaCore.Identity.OpenIddict` as its own authority and the `NovaCore.Modules.Identity`
  module is removed. `POST /api/v1/auth/login`, `/login/2fa`, `/refresh` and `/logout` are gone: clients sign in with
  Authorization Code + PKCE at `/connect/authorize` and `/connect/token`, and sign out with `/connect/revoke` and
  `/connect/endsession`. The other `/api/v1/auth/*` and `/api/v1/admin/*` endpoints keep their paths. The identity
  store's migrations now live in the Api project (`Identity/Migrations`, context `IdentityServerDbContext`, schema
  `identity`); an `identity` schema created by the old module has to be dropped before migrating. In Development
  `Jwt:Authority` is the host's https address (`https://localhost:5443`, the https launch profile).
- **Breaking (configuration and API):** `Jwt:Authority` is required in every environment, and only asymmetric
  signatures are accepted: `Jwt:SigningKey`, `Jwt:Issuer` and the built-in Development key are removed, as are
  `Jwt:AccessTokenMinutes` and `Jwt:RefreshTokenDays` (the identity provider's lifetimes are set on
  `OpenIddictServerOptions`). `ITokenService`, `JwtTokenService` and `AccessToken` are removed from `NovaCore.AspNetCore`:
  nothing in NovaCore issues tokens locally any more.
- `docker-compose.yml` pins its images (SQL Server `2022-CU27-ubuntu-22.04`, Seq `2026.1.17182`, Jaeger v2 `2.21.0`
  instead of the end-of-life v1 all-in-one). New `docker-compose.keycloak.yml` adds an optional Keycloak `26.7.4` with an
  example `novacore` realm (`deploy/keycloak/novacore-realm.json`: a public PKCE client for Scalar, the `novacore.api`
  audience, realm roles as a `role` claim) on `http://localhost:8180`. `.env.example` lists the compose passwords.
- The OpenAPI document declares the identity provider's Authorization Code flow (`OAuth2` scheme, under
  `Jwt:Authority`), and `NovaCore.Scalar` has a `MapCoreScalar(Action<ScalarOptions>)` overload. The Api host uses it
  to sign Scalar in with PKCE as the `scalar` client (`Identity:Clients` in `appsettings.Development.json`).
- Transactional outbox, write side: the domain events an entity raises are written to its module's `outbox_messages`
  table by the SaveChanges that saves the entity, in the same transaction, and the entity's buffer is cleared.
  `modelBuilder.AddOutbox()` (`NovaCore.EntityFrameworkCore.Messaging`) maps the table in the context's schema, and
  `AddModuleDbContext` adds the writing `OutboxInterceptor` to every module context. A context whose entities raise
  events without an outbox in its model fails the save instead of dropping them. Catalog and Payments map the outbox
  (migration `Outbox`: `catalog.outbox_messages`, `payments.outbox_messages`); neither raises events yet.
- Transactional outbox, dispatch side: `AddCorePersistence` registers a background service that delivers the events in
  every module's outbox to their `IDomainEventHandler<T>`s. It runs a pass at startup, then every 5 seconds on
  `TimeProvider`, oldest message first. A failed message is retried after newer ones, so there is no ordering
  guarantee. Each message gets a DI scope, which its handlers share. Each handler that
  finishes is recorded in `outbox_consumers`, so a retried message doesn't run those handlers again. A failed delivery
  is retried on the next pass; after 10 attempts the message stays in the outbox with its last error, for inspection.
  No transaction of its own: it works under `EnableRetryOnFailure`. Delivery is at least once and handlers must be
  idempotent. One dispatcher per database is assumed. Migration `OutboxDispatch` adds `Attempts`, `Error` and
  `ProcessedOnUtc` to `outbox_messages`, and the `outbox_consumers` table.
- Stock reservation (sample modules, D-034): a payment now takes its product's stock, so a product can no longer be sold
  without limit. The two modules keep the stock and the payment consistent through the outbox:
  - A payment is saved pending together with its `PaymentCreated` event. The event lives in the new
    `NovaCore.Modules.Payments.Contracts` project, which other modules reference instead of the Payments module.
  - The Catalog module's `ReserveStockForPayment` takes the stock with `Product.RemoveStock`, or refuses when the
    product is gone, inactive or short of stock. Stock never goes below zero. Its answer is a `StockReservation` row
    keyed by the payment, saved with the stock change and with a `StockReserved` or `StockReservationFailed` event
    (`NovaCore.Modules.Catalog.Contracts`). A redelivered request finds the row and changes nothing.
  - The Payments module's answer handler completes or fails the payment. A payment settles once; the same answer again
    changes nothing, and the other answer is refused.
  - `POST /api/v1/payments` still answers 201 with a pending payment and keeps its 404/400/409 checks. The outcome shows
    up in `GET /api/v1/payments` within two dispatcher passes when the deliveries succeed; each failed delivery adds a
    pass. Two requests for the last unit can both be accepted; one of them then fails. Migration `StockReservations`
    adds `catalog.stock_reservations`.

### Changed

- Package IDs carry the `BMD.` prefix (`BMD.NovaCore.AspNetCore`, ...): other owners publish `NovaCore.*` packages on
  nuget.org, `NovaCore.AspNetCore` and `NovaCore.Templates` among them. Assembly and namespace names don't change.
- `dotnet new install .` no longer turns this repository into a template (the root `.template.config` is gone); the
  template is the `BMD.NovaCore.Templates` package.

- `AddCoreObservability` (`NovaCore.OpenTelemetry`) sets up the log signal itself: `ILogger` records go through
  OpenTelemetry with their rendered message and scopes, and are exported over OTLP with the metrics and traces when
  `OTEL_EXPORTER_OTLP_ENDPOINT` is set. Before, OTLP export turned logs on implicitly without the message and scopes. A
  host that uses Serilog (`AddCoreLogging`) is unaffected: Serilog doesn't write to other logging providers.

- `outbox_consumers` is keyed by the message row (`MessageId`, the outbox's `bigint` key) and the handler, with a
  cascading foreign key, instead of the event id: narrow and ever-increasing like the outbox's own key. The
  `OutboxConsumersByMessage` migrations carry existing records over. The outbox dispatcher deletes processed messages,
  and with them their records, 7 days after they were processed; messages left for inspection stay.

- `ToHttpResult` returns typed unions instead of `IResult`: `Result` → `Results<NoContent, ProblemHttpResult>`,
  `Result<T>` → `Results<Ok<T>, ProblemHttpResult>`, and `ToHttpResult(value => TypedResults.Created(...))` →
  `Results<TSuccess, ProblemHttpResult>`; `Problem(Error)` returns `ProblemHttpResult`. The `(Result, int)` overload is
  removed. Module handlers return these unions and drop their success `.Produces<T>()`; the OpenAPI document is
  unchanged for them. The identity provider's `/api/v1/auth/*` and `/api/v1/admin/*` endpoints return typed results
  too, so their responses (bodies, 204s, 400/404/409) now appear in the OpenAPI document instead of an untyped 200.
  Response bodies are unchanged.

- `ArgumentException`, `FormatException`, `KeyNotFoundException`, `UnauthorizedAccessException` and an
  `OperationCanceledException` the server raised itself are answered with 500 instead of 400/404/403/499: they are bugs,
  not client errors. A client's abort is still the framework's 499. The framework's exception handler middleware logs
  the 500s (`UnhandledException`, Error) instead of the core; `AppException`s and bad requests are no longer logged, like
  a failed `Result`. Response titles and types are unchanged.

- Every project builds with the `latest-recommended` analyzers, `EnforceCodeStyleInBuild` and `TreatWarningsAsErrors`.
  Low and moderate NuGet advisories (NU1901/NU1902) stay warnings.
- **Breaking:** `Result<T>.Success(T)` and `Result<T>.Failure(Error)` are no longer public. Use `Result.Success<T>(value)`,
  `Result.Failure<T>(error)` or the implicit conversions. Note that `Result<T>.Failure(error)` still compiles, but it now
  binds to the inherited `Result.Failure(Error)` and returns a non-generic `Result`.
- **Breaking (binary):** `ResultHttpExtensions.ToHttpResult` no longer has optional parameters. It has four overloads:
  `(Result)`, `(Result, int)`, `(Result<T>)`, `(Result<T>, Func<T, IResult>?)`. Existing source compiles and behaves
  unchanged.
- The OpenAPI document now includes descriptions taken from the XML docs of the packable projects (for example on the
  `PagedList` schemas). .NET 10's OpenAPI source generator picks them up automatically.
- **Breaking:** the packages are restructured to the target package map (docs/plan/ANALYSIS.md §4). Package names and
  namespace roots change; the members keep their names and behaviour:
  - `NovaCore.Core.Abstractions` → `NovaCore.Abstractions`.
  - New `NovaCore.EntityFrameworkCore` (Microsoft packages only, no ASP.NET Core): `AddModuleDbContext`,
    `AuditableEntityInterceptor`, `DatabaseMigrationService` and `DomainEventDispatcher`, moved out of
    `NovaCore.Core.Infrastructure`. Hosts register them with the new `builder.AddCorePersistence()`, called before the
    modules; `AddCoreWeb`/`AddCoreInfrastructure` no longer do.
  - `NovaCore.Core.Web` and the rest of `NovaCore.Core.Infrastructure` (ProblemDetails exception handling, the
    `AppException` types, `ResultHttpExtensions`) → `NovaCore.AspNetCore`. The
    `NovaCore.Core.Infrastructure` package no longer exists.
  - New add-on `NovaCore.Serilog`: `AddCoreLogging` moved here from `AddCoreDefaults`, which no longer configures
    logging. `UseCoreWeb` no longer calls `UseSerilogRequestLogging`; the host calls it before `UseCoreWeb`.
  - New add-on `NovaCore.OpenTelemetry`: `AddCoreObservability` moved here from `AddCoreDefaults`, which now only adds
    health checks and the HttpClient resilience handler.
  - New add-on `NovaCore.Scalar`: `app.MapCoreScalar()` maps the Scalar UI in Development. `UseCoreWeb` still maps the
    OpenAPI document but no longer the Scalar UI.
  - `ValidationFilter<T>` and `ValidationExceptionHandler` (FluentValidation) are removed (see the validation entry
    below), so the core packages depend on Microsoft packages only.
- **Breaking:** modules are registered explicitly with `builder.AddModule<TModule>()` and mapped in that order.
  `AddModules()` and the assembly-scanning `ModuleLoader` are removed, and so is `IModule.IsEnabled` (it was never
  configurable): leave a module out by not adding it.
  Adding the same module twice throws at registration.
- `AddModuleDbContext` also registers `AuditableEntityInterceptor` (if not already registered), so a module's context
  resolves even before the host calls `AddCorePersistence`.
  - `NovaCore.Modules.Catalog.Contracts` is no longer packed. The Catalog module is sample code; only the building
    blocks are NuGet packages.
- Logging goes through source-generated `[LoggerMessage]` methods (`GlobalExceptionHandler`, `DatabaseMigrationService`,
  the Identity security audit log, seeder and development email sender). Levels and message templates are unchanged;
  every entry now carries an explicit event ID and event name.
- Configuration goes through the options pattern and is validated when the host starts. `Jwt`, `RateLimiting`, `Cors`,
  `Cache` and `Database` are read when first used rather than at registration, so configuration added after `CreateBuilder` (for
  example by `WebApplicationFactory`) now applies. Invalid values stop startup with a message naming the setting:
  - a missing `Jwt:SigningKey` outside Development, or one shorter than 32 bytes;
  - an empty `Jwt:Issuer`/`Jwt:Audience`, non-positive token lifetimes, or `Jwt:RefreshTokenDays` above 36,500;
  - a non-positive `RateLimiting:PermitLimit`/`WindowSeconds` or `Cache:DefaultExpiration`;
  - a `Cors:AllowedOrigins` entry that is not a bare origin (`*`, or one with a path or trailing slash);
  - a `Database:ApplyMigrations` value that is not a boolean.
- **Breaking:** `JwtOptions` is registered as `IOptions<JwtOptions>` instead of a plain singleton, and
  `JwtTokenService` takes `IOptions<JwtOptions>`. `AddCoreAuthentication`, `AddCoreInfrastructure` and `AddCoreCaching`
  no longer take `IConfiguration` (nor `IHostEnvironment`); they read both from DI.
- The time comes from an injected `TimeProvider` (`TimeProvider.System` unless the host registers another):
  audit stamps, access-token `iat`/`exp`, refresh-token creation, expiry and revocation, user creation and the admin
  lockout listing. Entities no longer default `CreatedAtUtc` to the current time; it is `required`, and the code that
  creates them sets it.
- **Breaking:** `AccessToken` carries `IssuedAtUtc`, and `ExpiresInSeconds` is the token's lifetime
  (`ExpiresAtUtc - IssuedAtUtc`) instead of the time left when read. The token response's `expiresIn` is now the full
  lifetime (e.g. 900 instead of 899). `JwtTokenService` and `AuditableEntityInterceptor` take a `TimeProvider`.
- **Breaking:** `/health` and `/alive` are mapped in Development only (`MapDefaultEndpoints`). A production host that
  needs probes maps its own health endpoints.
- Every module DbContext registered with `AddModuleDbContext` gets a database health check (`AddDbContextCheck`, named
  after the context, tagged `ready`), so `/health` reports `Unhealthy` when a module database can't be reached.
  `NovaCore.EntityFrameworkCore` references `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore`.
- **Breaking:** `DatabaseMigrationService` is internal. `AddCorePersistence` always registers it and it reads
  `Database:ApplyMigrations` when the host starts. `NovaCore.EntityFrameworkCore` references
  `Microsoft.Extensions.Options.ConfigurationExtensions` instead of `Microsoft.Extensions.Configuration.Binder` (which
  still comes transitively).
- **Breaking:** request validation is .NET 10's built-in Minimal API validation instead of FluentValidation.
  - The rules are DataAnnotations on the request records. Each module calls `services.AddValidation()` in
    `AddModule`, because the source generator only covers the assembly that makes the call.
  - The host no longer registers a validation exception handler, and there is no `AddValidationExceptionHandler()` to
    call.
  - The 400 response keeps its shape: `application/problem+json`, `type`, `status`, `instance`, `traceId`, and `errors`
    keyed by property name.
  - Its `title` is now the framework default "One or more validation errors occurred." instead of "Validation failed".
    The handlers' own validation responses already used that title. The messages are the DataAnnotations ones.
- **Breaking:** permission authorization no longer uses a custom policy provider.
  - `RequirePermissionAttribute` (an `AuthorizeAttribute` that implements `IAuthorizationRequirementData`) carries the
    `PermissionRequirement` itself.
  - `RequirePermission(...)` keeps its signature and now attaches that attribute.
  - `PermissionPolicyProvider`, with its `perm:` policy names, is removed, and so is `HasPermissionAttribute`. Use
    `[RequirePermission(...)]` instead.
  - Behaviour is unchanged: anonymous callers get 401, callers without the permission (or the `Administrator` role)
    get 403. .NET 10 enforces the attribute on Minimal API and routed endpoints.
- **Breaking (configuration):** JWT bearer tokens are validated against an OpenID Connect provider, `Jwt:Authority`.
  Its issuer and signing keys are discovered from `{Authority}/.well-known/openid-configuration` and its JWKS, and only
  asymmetric algorithms (RS/PS/ES 256–512) are accepted.
  - Outside Development `Jwt:Authority` is required and must be an absolute `https` URI.
  - The symmetric `Jwt:SigningKey` (HS256) is accepted in Development only; anywhere else the host refuses to start
    with one. In Development, with neither setting, the built-in development key still applies.
  - As a result the Identity module's own HS256 tokens are validated only in Development, and issuing one elsewhere
    fails with a message naming `Jwt:SigningKey` (`JwtTokenService`).
- **Breaking (behaviour):** permissions are resolved on the server, never read from the access token.
  `AddCoreAuthorization` registers a claims transformation that discards any `permission` claim in the token and adds
  the permissions a registered `IPermissionResolver` returns. They are cached in HybridCache per `sub` and security
  stamp (`NovaClaims.SecurityStamp`) for `Cache:PermissionExpiration` (default 5 minutes, validated on start), so a role
  change reaches a signed-in user within that time. A host must register an `IPermissionResolver`, or it refuses to
  start in any environment; the Identity module
  registers `IdentityPermissionResolver` (role and direct permission claims from its store), and its access tokens no
  longer carry `permission` claims.
- **Breaking (API):** the domain-event buffer (`DomainEvents`, `Raise`, `ClearDomainEvents`) moved from `Entity<TId>` to
  a new non-generic base class, `Entity`, so the persistence layer can read any entity's events without its key type.
  Code that derives from `Entity<TId>` or `AuditableEntity<TId>` compiles unchanged.
- `PUT` and `DELETE /api/v1/products/{id}` (Catalog sample module) answer 409 with code `product.concurrency_conflict`
  when the product's stock changed after the request read it. `Stock` is now a concurrency token, so a write can't
  undo a sale. The OpenAPI document lists the 409 response for both. Migration `StockConcurrencyToken` only brings the
  model snapshot up to date; the schema doesn't change.
- **Breaking (API and behaviour):** `IDomainEventDispatcher` is registered scoped and resolves the handlers from the
  caller's scope; as a singleton it resolved them from the root provider, which failed for scoped handlers. Each event
  type's handlers are invoked through a cached, strongly typed wrapper instead of `MethodInfo.Invoke` per call.
  `DomainEventDispatcher` is now internal; use `IDomainEventDispatcher`.

### Removed

- `IDomainEventDispatcher` (and its implementation), the in-process way to run domain-event handlers. Nothing called
  it, and an event dispatched through it skipped the transactional outbox. Events go through the outbox only.

- `GlobalExceptionHandler`. Its mapping is now the exception handler middleware's own fallback
  (`ExceptionHandlerOptions.StatusCodeSelector` and the ProblemDetails customization), so an `IExceptionHandler` a project
  registers runs first, whether it was added before or after `AddCoreWeb`; before, the catch-all handler registered by
  `AddCoreWeb` answered first and later handlers never ran.

- Unused dependencies and wiring: `Scrutor` (never called), `Asp.Versioning.Http` + `AddApiVersioning` (no endpoint used a
  version set), `AddOutputCache`/`UseOutputCache` (no policy or endpoint used it).
- **Breaking:** `PagedList<T>.Empty(int)` (it had no callers).
- **Breaking:** `ICacheService` and `CacheEntryOptions` (`NovaCore.Abstractions`) and `HybridCacheService`
  (`NovaCore.AspNetCore`). .NET's `HybridCache` is already an abstraction, so inject it directly. `AddCoreCaching` still
  registers it with `Cache:DefaultExpiration` as the default entry lifetime.
- The `EXTEXP0018` warning suppression. `Microsoft.Extensions.Caching.Hybrid` 10.0.0 no longer marks its APIs
  experimental.
- The `FluentValidation` and `FluentValidation.DependencyInjectionExtensions` packages: they are gone from central
  package management and from the package-policy allowlist, since nothing uses them after the move to built-in
  validation.
- `Payment.Refund()` and `PaymentStatus.Refunded` (Payments sample module): nothing called them.

### Security

- `/connect/endsession` no longer signs a browser out on any GET: a signed-in browser gets a question, and only its form's
  POST, with an antiforgery token, ends the session (logout CSRF). A signed-out browser goes on to the post-logout
  redirect as before.
- The sign-in page checks a password hash for an unknown email too, so its response time no longer reveals which
  addresses have accounts.
- A wrong current password at `/api/v1/auth/change-password` counts toward lockout (audited as `SECURITY
  account_locked_out` when it locks the account), and a locked account's password doesn't change; before, a stolen access token allowed unlimited guesses within the rate limit.

- `System.Security.Cryptography.Pkcs` 9.0.11, which Microsoft.Data.SqlClient brings under EF Core's SQL Server
  provider, had two high-severity denial-of-service advisories (CVE-2026-84008, CVE-2026-70162; GHSA-846f-f764-76mx,
  GHSA-2fmv-rv2c-59x7) and failed the restore. Every project that references the SQL Server provider (the Catalog and
  Payments modules, the Api host) references the patched 10.0.13 directly; no packable package is affected.

- `NovaCore.Identity.OpenIddict` stops the host outside Development unless the host configured a Data Protection key
  store (`PersistKeysToFileSystem`, `PersistKeysToDbContext`, a blob or Redis store). The sign-in cookies, antiforgery
  tokens and email confirmation links are protected with these keys; the framework's fallback store is lost when a
  container is replaced and differs between instances, which signed users out and broke links without an error.

- The `Administrator` role no longer bypasses permission checks through the token's `role` claim, which a removed
  administrator kept until the token expired. Permissions, an administrator's included, are resolved on the server:
  the identity provider's resolver gives an `Administrator` member every permission the modules declare, so a removed
  administrator loses them within `Cache:PermissionExpiration`. `HttpContextCurrentUser.SuperAdminRole` is removed and
  `ICurrentUser.HasPermission` checks the resolved permissions only.

- Authorization is closed by default: `AddCoreAuthorization` sets a fallback policy that requires an authenticated
  caller, so an endpoint without authorization metadata (a forgotten `RequirePermission`) is no longer public, and a
  request that matches no endpoint gets 401 instead of 404 when anonymous. The endpoints meant to be public declare
  `AllowAnonymous`: health, the OpenAPI document, Scalar, the identity provider's `/connect/*` endpoints and sign-in
  pages, registration and email confirmation.
- With an empty `Cors:AllowedOrigins`, only Development allows any origin; other environments allow none (previously
  every origin, in every environment).

- `docker-compose.yml` reads the SQL Server SA password from a git-ignored `.env` file instead of a hard-coded value.
- Carried-over account flaws closed in `NovaCore.Identity.OpenIddict`: the sign-in page says "confirm your email" only
  after the right password, and a wrong one counts toward lockout (the old login answered "email not confirmed" for any
  password, which revealed unconfirmed accounts); `/api/v1/auth/2fa/setup` answers 409 once two-factor authentication
  is enabled instead of returning the authenticator key, with which the holder of an access token could compute codes
  and turn 2FA off.
- Fixed two high-severity transitive vulnerabilities by updating the top-level packages: `Microsoft.OpenApi` 2.0.0
  ([GHSA-v5pm-xwqc-g5wc](https://github.com/advisories/GHSA-v5pm-xwqc-g5wc)) and `SQLitePCLRaw.lib.e_sqlite3` 2.1.11
  ([GHSA-2m69-gcr7-jv3q](https://github.com/advisories/GHSA-2m69-gcr7-jv3q)). ASP.NET Core and EF Core packages → 10.0.12,
  OpenTelemetry → 1.19.x, Scalar → 2.17.9.
- NuGet audit: high (NU1903) and critical (NU1904) vulnerabilities now fail the restore.
- `LoggingEmailSender`, which writes email bodies (including confirmation tokens) to the log, is registered only in
  Development. In any other environment the host fails at startup with a clear error unless a real `IEmailSender` is
  registered.
- `GlobalExceptionHandler` sends only `AppException` messages to the client. Other exceptions it maps to a 4xx status
  (`ArgumentException`, `FormatException`, `UnauthorizedAccessException`, `KeyNotFoundException`) keep their status
  code, but their message (which can carry connection strings, paths or other internals) is only logged.

### Fixed

- Registering through `NovaCore.Identity.OpenIddict` without a seeded `User` role (seeding off, the Development
  default) answered 500 after creating the account, and sent no confirmation email. The account now starts without a
  role and gets its confirmation link.

- A request body Minimal APIs can't read (malformed JSON in Development, where they throw `BadHttpRequestException`)
  answers with the exception's status (400) instead of 500.

- The ProblemDetails `instance` member is a URI reference, the request path (e.g. `/api/v1/products/42`), instead of
  `"GET /api/v1/products/42"`. The query string is left out.

- The `"strict"` rate-limit policy (used by `/api/v1/auth`) is now partitioned per client IP. Before, it was a single
  shared counter, so one client could exhaust it and lock every other client out of login.
- `IDomainEvent.EventId` and `OccurredOnUtc` returned a new value on every read (default interface members). They are
  now plain interface properties, and the new `DomainEvent` base record fixes both when the event is created.
  **Breaking:** events must derive from `DomainEvent` (or implement the two properties themselves).
