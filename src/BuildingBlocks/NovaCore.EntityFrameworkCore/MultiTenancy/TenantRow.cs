using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace NovaCore.EntityFrameworkCore.MultiTenancy;

/// <summary>
/// Looks a tracked tenant entity's row up by its key in the scope's tenant, for a save that doesn't reach the
/// tenant's column and whose model doesn't let it write that column (<see cref="TenantWriteGuard"/>).
/// </summary>
internal static class TenantRow
{
    private static readonly MethodInfo Rows =
        typeof(TenantRow).GetMethod(nameof(RowsOf), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>Whether the scope's tenant has a row with the entity's key.</summary>
    public static bool Exists(EntityEntry entry) => Query(entry).Any();

    /// <inheritdoc cref="Exists" />
    public static Task<bool> ExistsAsync(EntityEntry entry, CancellationToken cancellationToken) =>
        Query(entry).AnyAsync(cancellationToken);

    // Covariant: a query of the entity's own type.
    private static IQueryable<object> Query(EntityEntry entry) =>
        (IQueryable<object>)Rows.MakeGenericMethod(entry.Metadata.ClrType)
            .Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, [entry], culture: null)!;

    // The tenant filter narrows the query to the scope's tenant; the module's own filters (archived rows, say) are off.
    private static IQueryable<TEntity> RowsOf<TEntity>(EntityEntry entry)
        where TEntity : class
    {
        var rows = entry.Context.Set<TEntity>().IgnoreQueryFilters(TenantQueryFilter.OthersOf(entry.Metadata));
        foreach (var property in entry.Metadata.FindPrimaryKey()!.Properties)
        {
            var (name, value) = (property.Name, entry.Property(property).CurrentValue);
            rows = rows.Where(row => Equals(EF.Property<object>(row, name), value));
        }

        return rows;
    }
}
