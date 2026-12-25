using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;
using NovaCore.Abstractions.Results;
using NovaCore.AspNetCore.Authorization;
using NovaCore.EntityFrameworkCore.MultiTenancy;

namespace NovaCore.MultiTenancy;

/// <summary>
/// The tenants, their members and their life cycle (active, suspended, closed, deleted): what a product's own endpoints
/// build on (who may open a tenant, how members are invited, how long a closed tenant's data is kept, are the
/// product's). A change of a tenant's access takes effect on the next request on this server: it drops
/// the cached decisions (<see cref="PermissionCacheExtensions"/>); another server's memory keeps its own until
/// <c>Cache:PermissionExpiration</c> passes. Resolve it from DI (scoped; <c>AddCoreMultiTenancy</c>).
/// </summary>
/// <remarks>
/// It checks no permission and ignores the scope's tenant: every method works on the tenant or the subject it is given,
/// in a scope of any tenant or of none. The caller authorizes the request first, and passes the request's own tenant or
/// subject where that is all the request may see.
/// </remarks>
public sealed class TenantDirectory
{
    private readonly MultiTenancyDbContext store;
    private readonly TenantData tenantData;
    private readonly HybridCache cache;
    private readonly IOptions<MultiTenancyOptions> options;
    private readonly TimeProvider timeProvider;

    // Internal, as the options are: DI builds it through a factory (AddCoreMultiTenancy).
    internal TenantDirectory(
        MultiTenancyDbContext store,
        TenantData tenantData,
        HybridCache cache,
        IOptions<MultiTenancyOptions> options,
        TimeProvider timeProvider)
    {
        this.store = store;
        this.tenantData = tenantData;
        this.cache = cache;
        this.options = options;
        this.timeProvider = timeProvider;
    }

    /// <summary>Opens a tenant, active, with no members.</summary>
    /// <param name="name">The tenant's name, at most 200 characters.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>The new tenant's id.</returns>
    public async Task<Guid> CreateAsync(string name, CancellationToken cancellationToken)
    {
        CheckName(name);

        var tenant = new Tenant
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            Status = TenantStatus.Active,
            StatusChangedOnUtc = timeProvider.GetUtcNow()
        };
        store.Tenants.Add(tenant);
        await store.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return tenant.Id;
    }

    /// <summary>
    /// Changes a tenant's name, under the rules of <see cref="CreateAsync"/>. An active, suspended or closed tenant is
    /// renamed; its status and a closed tenant's retention stay as they are. The next read shows the new name: nothing
    /// caches it. The caller checks that the request may rename the tenant.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="name">The new name, at most 200 characters. Names aren't unique.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>Success (also when it already has the name), <c>tenant.not_found</c>, or <c>tenant.deleting</c>.</returns>
    public async Task<Result> RenameAsync(Guid tenantId, string name, CancellationToken cancellationToken)
    {
        CheckName(name);

        // Conditional like a status change, so it never writes to a tenant whose deletion has started. The permission cache
        // holds the tenant's id and the caller's permissions, not the name, so there is nothing to drop.
        var renamed = await store.Tenants
            .Where(tenant => tenant.Id == tenantId && tenant.Status != TenantStatus.Deleting)
            .ExecuteUpdateAsync(set => set.SetProperty(tenant => tenant.Name, name), cancellationToken)
            .ConfigureAwait(false);
        if (renamed > 0)
            return Result.Success();

        return await StatusOfAsync(tenantId, cancellationToken).ConfigureAwait(false) is null
            ? NotFound(tenantId)
            : Deleting(tenantId);
    }

    /// <summary>
    /// Makes <paramref name="subject"/> a member of the tenant with <paramref name="roles"/>, or sets the roles of a
    /// member. The member's next request works with them.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="subject">The member's subject (the access token's <c>sub</c>).</param>
    /// <param name="roles">The roles the member holds in the tenant, each one of <c>MultiTenancy:Roles</c>.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>Success, <c>tenant.not_found</c>, or <c>tenant.unknown_role</c>.</returns>
    public async Task<Result> AddMemberAsync(
        Guid tenantId, string subject, IReadOnlyCollection<string> roles, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(subject.Length, TenantMembership.MaxSubjectLength, nameof(subject));
        ThrowIfNul(subject, nameof(subject));
        ArgumentNullException.ThrowIfNull(roles);

        if (roles.FirstOrDefault(role => !options.Value.Roles.ContainsKey(role)) is { } unknown)
            return Result.Failure(Error.Validation("tenant.unknown_role", $"'{unknown}' is not a role of MultiTenancy:Roles."));

        if (!await store.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken).ConfigureAwait(false))
            return NotFound(tenantId);

        var membership = await store.Memberships.FindAsync([tenantId, subject], cancellationToken).ConfigureAwait(false);
        if (membership is null)
        {
            var added = store.Memberships.Add(new TenantMembership { TenantId = tenantId, Subject = subject, Roles = [.. roles] });
            try
            {
                await store.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // A concurrent call may have added the member after the read above: then this one sets the member's roles.
                added.State = EntityState.Detached;
                membership = await store.Memberships.FindAsync([tenantId, subject], cancellationToken).ConfigureAwait(false);
                if (membership is null)
                    throw;
            }
        }

        if (membership is not null)
        {
            membership.Roles = [.. roles];
            await store.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        await cache.RemovePermissionsAsync(subject, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// Ends <paramref name="subject"/>'s membership of the tenant, effective on their next request. A call that failed or
    /// was cancelled may have ended it already: repeat it, and access that is still cached ends with it, also when the
    /// answer is that there is no such member.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="subject">The member's subject.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>Success, or <c>tenant.member_not_found</c>.</returns>
    public async Task<Result> RemoveMemberAsync(Guid tenantId, string subject, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        if (HasNul(subject))
            return MemberNotFound(tenantId, subject);

        var removed = await store.Memberships
            .Where(membership => membership.TenantId == tenantId && membership.Subject == subject)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        // Also when no row was left to delete: a delete that committed without its answer arriving (a lost connection, a
        // caller that left) finds none when it is repeated, and nothing below has run for it yet.
        // The bulk delete leaves a copy this scope tracks; a later AddMemberAsync would find it instead of the database.
        if (store.Memberships.Local.FirstOrDefault(membership =>
                membership.TenantId == tenantId && string.Equals(membership.Subject, subject, StringComparison.Ordinal)) is { } tracked)
            store.Entry(tracked).State = EntityState.Detached;

        await cache.RemovePermissionsAsync(subject, cancellationToken).ConfigureAwait(false);
        return removed > 0
            ? Result.Success()
            : MemberNotFound(tenantId, subject);
    }

    /// <summary>
    /// Every member of one tenant with the roles held there, whatever the tenant's status, and no other tenant's members:
    /// what a tenant's member screen shows. The caller checks that the request may see them.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>
    /// The members, ordered by subject (none for a tenant without members), or <c>tenant.not_found</c>.
    /// </returns>
    public async Task<Result<IReadOnlyList<TenantMember>>> MembersAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var members = await store.Memberships
            .Where(membership => membership.TenantId == tenantId)
            .OrderBy(membership => membership.Subject)
            .Select(membership => new TenantMember(membership.Subject, membership.Roles))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // A membership needs its tenant (foreign key), so only an empty list leaves the question open.
        if (members.Count == 0 && await StatusOfAsync(tenantId, cancellationToken).ConfigureAwait(false) is null)
            return Result.Failure<IReadOnlyList<TenantMember>>(NotFound(tenantId).Error);

        return Result.Success<IReadOnlyList<TenantMember>>(members);
    }

    /// <summary>
    /// One member of a tenant with the roles held there, whatever the tenant's status: the answer of
    /// <see cref="MembersAsync"/> about one person, without reading everyone. The caller checks that the request may see it.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="subject">The person's subject (the access token's <c>sub</c>).</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The member, or null when the person isn't a member of the tenant or there is no such tenant.</returns>
    public async Task<TenantMember?> MemberAsync(Guid tenantId, string subject, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        if (HasNul(subject))
            return null;

        return await store.Memberships
            .Where(membership => membership.TenantId == tenantId && membership.Subject == subject)
            .Select(membership => new TenantMember(membership.Subject, membership.Roles))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The active tenants <paramref name="subject"/> is a member of, with the roles held in each, by name: what a tenant
    /// picker shows a signed-in caller. It leaves out suspended and closed tenants; a rule that must count every membership
    /// ("this person belongs to no other tenant") asks <see cref="MembershipsOfAsync"/>.
    /// </summary>
    /// <param name="subject">The caller's subject (the access token's <c>sub</c>).</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The memberships, ordered by the tenant's name.</returns>
    public async Task<IReadOnlyList<TenantMembershipSummary>> TenantsOfAsync(string subject, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        if (HasNul(subject))
            return [];

        // Ordered before the record is made: EF translates a member of an anonymous type, not of a record's constructor.
        return await store.Memberships
            .Where(membership => membership.Subject == subject)
            .Join(
                store.Tenants.Where(tenant => tenant.Status == TenantStatus.Active),
                membership => membership.TenantId,
                tenant => tenant.Id,
                (membership, tenant) => new { tenant.Id, tenant.Name, membership.Roles })
            .OrderBy(joined => joined.Name).ThenBy(joined => joined.Id)
            .Select(joined => new TenantMembershipSummary(joined.Id, joined.Name, joined.Roles))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Every membership of <paramref name="subject"/> with the tenant's status and the roles held there, by the tenant's
    /// name: suspended, closed and half deleted tenants too (<see cref="TenantStatus"/>). For a rule about the person, such
    /// as "belongs to no other tenant": a suspended or closed tenant can be active again. What the person may work in now
    /// is <see cref="TenantsOfAsync"/>. The caller checks that the request may see them: they name other tenants.
    /// </summary>
    /// <param name="subject">The person's subject (the access token's <c>sub</c>).</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The memberships, ordered by the tenant's name; none for an unknown subject.</returns>
    public async Task<IReadOnlyList<TenantMembershipDetails>> MembershipsOfAsync(string subject, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        if (HasNul(subject))
            return [];

        return await store.Memberships
            .Where(membership => membership.Subject == subject)
            .Join(
                store.Tenants,
                membership => membership.TenantId,
                tenant => tenant.Id,
                (membership, tenant) => new { tenant.Id, tenant.Name, tenant.Status, membership.Roles })
            .OrderBy(joined => joined.Name).ThenBy(joined => joined.Id)
            .Select(joined => new TenantMembershipDetails(joined.Id, joined.Name, joined.Status, joined.Roles))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Suspends an active tenant: it is no longer resolved for a request, so its members lose all access to it, until
    /// it is reactivated (<see cref="ActivateAsync"/>). A suspended tenant stays suspended; a closed one stays closed.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>Success, <c>tenant.not_found</c>, <c>tenant.closed</c>, or <c>tenant.deleting</c>.</returns>
    public Task<Result> SuspendAsync(Guid tenantId, CancellationToken cancellationToken) =>
        // Closing is the later stage: a closed tenant's retention runs from its closing, which a suspension would hide.
        ChangeStatusAsync(tenantId, TenantStatus.Suspended, [TenantStatus.Active], cancellationToken);

    /// <summary>
    /// Closes (offboards) a tenant, active or suspended: its members lose all access to it, as with a suspension, and its
    /// data is kept until <see cref="DeleteAsync"/> deletes it, after a retention the product chooses
    /// (<see cref="ClosedBeforeAsync"/>). Until then it can be reopened (<see cref="ActivateAsync"/>).
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>Success, <c>tenant.not_found</c>, or <c>tenant.deleting</c>.</returns>
    public Task<Result> CloseAsync(Guid tenantId, CancellationToken cancellationToken) =>
        ChangeStatusAsync(tenantId, TenantStatus.Closed, [TenantStatus.Active, TenantStatus.Suspended], cancellationToken);

    /// <summary>
    /// Makes a suspended or closed tenant active again: its members work in it from their next request on this server,
    /// with its data as it was. An active tenant stays active.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>Success, <c>tenant.not_found</c>, or <c>tenant.deleting</c>.</returns>
    public Task<Result> ActivateAsync(Guid tenantId, CancellationToken cancellationToken) =>
        ChangeStatusAsync(tenantId, TenantStatus.Active, [TenantStatus.Suspended, TenantStatus.Closed], cancellationToken);

    /// <summary>
    /// The tenants closed before <paramref name="cutoff"/>, the first closed first: the ones whose retention has passed
    /// when it is the time of the call minus the retention. NovaCore schedules no deletion; the product runs it. A tenant
    /// whose deletion failed half way is among them, so the next run finishes it.
    /// </summary>
    /// <param name="cutoff">The latest closing time to include, exclusive, in any offset.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The tenants' ids.</returns>
    public async Task<IReadOnlyList<Guid>> ClosedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        // PostgreSQL's timestamp with time zone takes a value in UTC only.
        var cutoffUtc = cutoff.ToUniversalTime();
        return await store.Tenants
            .Where(tenant => (tenant.Status == TenantStatus.Closed || tenant.Status == TenantStatus.Deleting)
                             && tenant.StatusChangedOnUtc < cutoffUtc)
            .OrderBy(tenant => tenant.StatusChangedOnUtc)
            .Select(tenant => tenant.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a closed tenant: its rows in every module context and the outbox messages its scopes saved
    /// (<see cref="TenantData"/>), then its memberships and the tenant itself. It can't be reopened afterwards, nor once
    /// the deletion has started (<see cref="TenantStatus.Deleting"/>). A call that failed half way leaves the tenant
    /// deleting with the rest of its data; repeat it.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancels the deletion.</param>
    /// <returns>Success, <c>tenant.not_found</c>, or <c>tenant.not_closed</c>.</returns>
    public async Task<Result> DeleteAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Claimed in one conditional update, so a reopening that races the deletion either comes first (and the deletion
        // is refused) or is refused itself: the data of a tenant that is open again is never deleted.
        var claimed = await store.Tenants
            .Where(tenant => tenant.Id == tenantId
                             && (tenant.Status == TenantStatus.Closed || tenant.Status == TenantStatus.Deleting))
            .ExecuteUpdateAsync(set => set.SetProperty(tenant => tenant.Status, TenantStatus.Deleting), cancellationToken)
            .ConfigureAwait(false);
        if (claimed == 0)
        {
            return await StatusOfAsync(tenantId, cancellationToken).ConfigureAwait(false) is { } status
                ? Result.Failure(Error.Conflict(
                    "tenant.not_closed", $"Tenant '{tenantId}' is {status}; only a closed tenant is deleted."))
                : NotFound(tenantId);
        }

        await tenantData.DeleteAsync(tenantId, cancellationToken).ConfigureAwait(false);

        // The tenant last, its memberships with it (cascade): until then a failed deletion can be repeated.
        await store.Tenants.Where(tenant => tenant.Id == tenantId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await cache.RemoveTenantPermissionsAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    // One conditional update from one of the statuses it may leave, so it never overwrites a change that came between
    // (a deletion that started, say). Staying in the status it already has changes nothing.
    private async Task<Result> ChangeStatusAsync(
        Guid tenantId, TenantStatus status, TenantStatus[] from, CancellationToken cancellationToken)
    {
        var changed = await store.Tenants
            .Where(tenant => tenant.Id == tenantId && from.Contains(tenant.Status))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(tenant => tenant.Status, status)
                    .SetProperty(tenant => tenant.StatusChangedOnUtc, timeProvider.GetUtcNow()),
                cancellationToken)
            .ConfigureAwait(false);
        if (changed == 0)
        {
            var current = await StatusOfAsync(tenantId, cancellationToken).ConfigureAwait(false);
            if (current is null)
                return NotFound(tenantId);
            if (current == TenantStatus.Deleting)
                return Deleting(tenantId);
            if (current != status)
                return Result.Failure(Error.Conflict("tenant.closed", $"Tenant '{tenantId}' is closed; reopen it first."));
        }

        await cache.RemoveTenantPermissionsAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    private async Task<TenantStatus?> StatusOfAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await store.Tenants
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => (TenantStatus?)tenant.Status)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

    // One rule for a new tenant's name and a renamed one's.
    private static void CheckName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, Tenant.MaxNameLength, nameof(name));
        ThrowIfNul(name, nameof(name));
    }

    // PostgreSQL's text can't hold a NUL and fails the statement; another database would store it. Refused on each, so no
    // membership has such a subject, and a question about one is answered without the database.
    private static void ThrowIfNul(string value, string parameterName)
    {
        if (HasNul(value))
            throw new ArgumentException("The value contains a NUL character.", parameterName);
    }

    private static bool HasNul(string value) => value.Contains('\0', StringComparison.Ordinal);

    private static Result MemberNotFound(Guid tenantId, string subject) =>
        Result.Failure(Error.NotFound("tenant.member_not_found", $"'{subject}' is not a member of tenant '{tenantId}'."));

    private static Result NotFound(Guid tenantId) =>
        Result.Failure(Error.NotFound("tenant.not_found", $"Tenant '{tenantId}' was not found."));

    private static Result Deleting(Guid tenantId) =>
        Result.Failure(Error.Conflict("tenant.deleting", $"Tenant '{tenantId}' is being deleted."));
}

/// <summary>A caller's membership of an active tenant.</summary>
/// <param name="TenantId">The tenant's id, which the caller's requests name.</param>
/// <param name="Name">The tenant's name.</param>
/// <param name="Roles">The roles the caller holds there.</param>
public sealed record TenantMembershipSummary(Guid TenantId, string Name, IReadOnlyList<string> Roles);

/// <summary>A person's membership of a tenant, whatever the tenant's status.</summary>
/// <param name="TenantId">The tenant's id.</param>
/// <param name="Name">The tenant's name.</param>
/// <param name="Status">Where the tenant is in its life cycle; the person works in it only while it is active.</param>
/// <param name="Roles">The roles the person holds there.</param>
public sealed record TenantMembershipDetails(Guid TenantId, string Name, TenantStatus Status, IReadOnlyList<string> Roles);

/// <summary>A member of a tenant.</summary>
/// <param name="Subject">The member's subject (the access token's <c>sub</c>).</param>
/// <param name="Roles">The roles the member holds in the tenant.</param>
public sealed record TenantMember(string Subject, IReadOnlyList<string> Roles);
