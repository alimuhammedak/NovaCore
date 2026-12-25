using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NovaCore.Abstractions.Entities;
using NovaCore.Abstractions.Identity;

namespace NovaCore.EntityFrameworkCore.Persistence;

/// <summary>
/// Stamps <see cref="IAuditableEntity"/> rows with who/when on every save, in one place, so no
/// handler ever has to remember to set CreatedBy/ModifiedAt. <c>AddModuleDbContext</c> adds it to every module context.
/// A save that adds, changes or removes only an entity the row owns (<c>OwnsOne</c>, <c>OwnsMany</c>, nested ones too)
/// modifies the row. The time comes from the injected <see cref="TimeProvider"/>. "Who" is the caller's subject
/// (<see cref="ICurrentUser.UserId"/>, the token's <c>sub</c>), or <c>system</c> without a caller: the subject never
/// changes, and it is a pseudonymous id rather than a user name, which can be an email address.
/// </summary>
public sealed class AuditableEntityInterceptor(ICurrentUser currentUser, TimeProvider timeProvider) : SaveChangesInterceptor
{
    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData, InterceptionResult<int> result)
    {
        Stamp(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Stamp(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Stamp(DbContext? context)
    {
        if (context is null)
            return;

        var now = timeProvider.GetUtcNow();
        var user = currentUser.UserId ?? "system";

        var tracked = context.ChangeTracker.Entries().ToList();
        foreach (var entry in tracked)
        {
            if (entry.Entity is not IAuditableEntity entity)
                continue;

            switch (entry.State)
            {
                case EntityState.Added:
                    entity.CreatedAtUtc = now;
                    entity.CreatedBy = user;
                    break;
                case EntityState.Modified:
                    StampModified(entity, now, user);
                    break;
            }
        }

        // EF Core detects changes after this, so the stamps make the owner's row part of the save.
        foreach (var owner in OwnedEntityChanges.UnchangedOwners(tracked).Select(entry => entry.Entity).OfType<IAuditableEntity>())
            StampModified(owner, now, user);
    }

    private static void StampModified(IAuditableEntity entity, DateTimeOffset now, string user)
    {
        entity.ModifiedAtUtc = now;
        entity.ModifiedBy = user;
    }
}
