using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using NovaCore.Abstractions.MultiTenancy;
using NovaCore.EntityFrameworkCore.Persistence;

namespace NovaCore.EntityFrameworkCore.MultiTenancy;

/// <summary>
/// Keeps a save inside the scope's tenant (<see cref="TenantContext"/>), for every <see cref="ITenantEntity"/> it saves:
/// a new row without a tenant gets the scope's, and the save fails when it would add a row of another tenant, change or
/// delete one, move a row to another tenant, or write a tenant row without a tenant. A save that adds, changes or removes
/// only an entity the row owns (<c>OwnsOne</c>, <c>OwnsMany</c>, nested ones too) changes the row. A detached copy that
/// claims the scope's tenant for another tenant's row, or holds what such a row owns, passes these checks and fails the save
/// as a <see cref="DbUpdateConcurrencyException"/> instead. <c>AddModuleDbContext</c> adds it to every module context. It sees what <c>SaveChanges</c> saves; <c>ExecuteUpdate</c>/<c>ExecuteDelete</c> reach
/// only the scope's rows through the query filter, and raw SQL is the caller's own.
/// </summary>
internal sealed class TenantWriteGuard : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        foreach (var entry in Guard(eventData.Context))
        {
            if (!TenantRow.Exists(entry))
                throw NotInTheTenant(entry);
        }

        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        foreach (var entry in Guard(eventData.Context))
        {
            if (!await TenantRow.ExistsAsync(entry, cancellationToken).ConfigureAwait(false))
                throw NotInTheTenant(entry);
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken).ConfigureAwait(false);
    }

    // Returns the entries whose row the save can't check itself: they are looked up before it.
    private static List<EntityEntry> Guard(DbContext? context)
    {
        if (context is null)
            return [];

        // Entries runs DetectChanges, so a tenant changed on a tracked entity shows as modified.
        var tracked = context.ChangeTracker.Entries().ToList();
        var owners = OwnedEntityChanges.UnchangedOwners(tracked);
        var entries = tracked.Where(OwnedEntityChanges.IsChanged)
            .Concat(owners)
            .Where(entry => entry.Entity is ITenantEntity)
            .ToList();
        if (entries.Count == 0)
            return [];

        var tenant = TenantQueryFilter.TenantOf(context)
            ?? throw new InvalidOperationException(
                $"Saving {Describe(entries[0])} needs a tenant, and this scope has none: a request gets its tenant once "
                + $"the caller is validated for it; other work gives its scope one ({nameof(TenantContext)}.{nameof(TenantContext.Use)}).");

        foreach (var entry in entries)
        {
            var entity = (ITenantEntity)entry.Entity;
            var tenantId = entry.Property(nameof(ITenantEntity.TenantId));
            var savedTenant = (Guid)tenantId.OriginalValue!;
            switch (entry.State)
            {
                case EntityState.Added when entity.TenantId == Guid.Empty:
                    entity.TenantId = tenant;
                    break;
                case EntityState.Added when entity.TenantId != tenant:
                    throw Refused(entry, "add a row of another tenant");
                case EntityState.Modified when tenantId.IsModified && entity.TenantId != savedTenant:
                    throw Refused(entry, "move a row to another tenant");
                case EntityState.Modified or EntityState.Deleted or EntityState.Unchanged when savedTenant != tenant:
                    throw Refused(entry, entry.State == EntityState.Deleted ? "delete a row of another tenant" : "change a row of another tenant");
            }
        }

        // An entity in several tables (TPT, a split one) is updated in the tables that change, and only one has the tenant.
        return CheckWithTheSave(owners.Concat(entries.Where(entry =>
            entry.State == EntityState.Modified && entry.Metadata.GetTableMappings().Skip(1).Any())));
    }

    // The entries only say what the context was told: a detached copy can claim the scope's tenant for a row of another.
    // An UPDATE of the row with the tenant finds that out (it is a concurrency token), but these entries may have none: an
    // owner whose owned rows alone change, an entity whose other table alone does. They get one that writes a column its
    // value again: the tenant, or for an owned owner with a key of its own the key of its owner (when that is part of the
    // key, the changed row's own key names it). Returns the entries whose tenant the model doesn't let a save write (part
    // of a key, say).
    private static List<EntityEntry> CheckWithTheSave(IEnumerable<EntityEntry> entries)
    {
        var toLookUp = new List<EntityEntry>();
        foreach (var entry in entries)
        {
            if (entry.Metadata.FindOwnership() is { } ownership)
            {
                foreach (var property in ownership.Properties.Where(property => property.IsConcurrencyToken && IsWritable(property)))
                    entry.Property(property).IsModified = true;
            }
            else if (entry.Entity is ITenantEntity)
            {
                var tenantId = entry.Property(nameof(ITenantEntity.TenantId));
                if (IsWritable(tenantId.Metadata))
                    tenantId.IsModified = true;
                else
                    toLookUp.Add(entry);
            }
        }

        return toLookUp;
    }

    private static bool IsWritable(IReadOnlyProperty property) => property.GetAfterSaveBehavior() == PropertySaveBehavior.Save;

    private static DbUpdateConcurrencyException NotInTheTenant(EntityEntry entry) =>
        new($"Saving {Describe(entry)}, or what it owns, found no row with its key in the scope's tenant.");

    private static InvalidOperationException Refused(EntityEntry entry, string what) =>
        new($"Saving {Describe(entry)} would {what}: a scope writes only its own tenant's rows.");

    private static string Describe(EntityEntry entry) => entry.Metadata.DisplayName();
}
