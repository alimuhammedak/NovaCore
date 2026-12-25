using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace NovaCore.EntityFrameworkCore.Persistence;

/// <summary>
/// The owners a save changes through their owned entities only. EF Core tracks an owned entity (<c>OwnsOne</c>,
/// <c>OwnsMany</c>) on an entry of its own, so its change leaves the owner's entry <see cref="EntityState.Unchanged"/>, and
/// a rule about the owner's row has to look for it.
/// </summary>
internal static class OwnedEntityChanges
{
    /// <summary>
    /// The unchanged entries among <paramref name="tracked"/> that own an added, modified or deleted entity, directly or
    /// through another owned one; each once. Without a changed owned entity it only looks at the entries' states.
    /// </summary>
    /// <param name="tracked">Every entry of the context, after its changes were detected.</param>
    public static List<EntityEntry> UnchangedOwners(IReadOnlyCollection<EntityEntry> tracked)
    {
        var owners = new List<EntityEntry>();
        var pending = new Stack<EntityEntry>(tracked.Where(entry => IsChanged(entry) && entry.Metadata.IsOwned()));
        if (pending.Count == 0)
            return owners;

        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var principals = new Dictionary<IForeignKey, ILookup<object?[], EntityEntry>>();
        while (pending.TryPop(out var owned))
        {
            foreach (var owner in OwnersOf(owned, tracked, principals).Where(owner => visited.Add(owner.Entity)))
            {
                if (owner.State == EntityState.Unchanged)
                    owners.Add(owner);
                if (owner.Metadata.IsOwned())
                    pending.Push(owner);
            }
        }

        return owners;
    }

    /// <summary>Whether a save writes the entry's own values.</summary>
    public static bool IsChanged(EntityEntry entry) =>
        entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted;

    // Found by the ownership's foreign key: the owner's navigation no longer holds a removed entity. An entity moved from
    // one owner to another has two, the one its original key names and the one its current key names.
    private static IEnumerable<EntityEntry> OwnersOf(
        EntityEntry owned, IReadOnlyCollection<EntityEntry> tracked, Dictionary<IForeignKey, ILookup<object?[], EntityEntry>> principals)
    {
        var ownership = owned.Metadata.FindOwnership()!;
        if (!principals.TryGetValue(ownership, out var byKey))
        {
            // The owner's type or one derived from it.
            var key = ownership.PrincipalKey.Properties;
            byKey = tracked
                .Where(entry => ownership.PrincipalEntityType.IsAssignableFrom(entry.Metadata))
                .ToLookup(entry => ValuesOf(entry, key, original: false), new KeyComparer(key));
            principals.Add(ownership, byKey);
        }

        return byKey[ValuesOf(owned, ownership.Properties, original: true)]
            .Concat(byKey[ValuesOf(owned, ownership.Properties, original: false)]);
    }

    private static object?[] ValuesOf(EntityEntry entry, IReadOnlyList<IProperty> properties, bool original) =>
        [.. properties.Select(property => original ? entry.Property(property).OriginalValue : entry.Property(property).CurrentValue)];

    // Compares key values as EF Core does: a byte[] by its bytes, a string under the property's own comparer.
    private sealed class KeyComparer(IReadOnlyList<IProperty> key) : IEqualityComparer<object?[]>
    {
        private readonly ValueComparer[] _comparers = [.. key.Select(property => property.GetKeyValueComparer())];

        public bool Equals(object?[]? x, object?[]? y) =>
            x is not null && y is not null
            && _comparers.Index().All(comparer => comparer.Item.Equals(x[comparer.Index], y[comparer.Index]));

        public int GetHashCode(object?[] obj)
        {
            var hash = new HashCode();
            foreach (var (index, comparer) in _comparers.Index())
                hash.Add(obj[index] is { } value ? comparer.GetHashCode(value) : 0);
            return hash.ToHashCode();
        }
    }
}
