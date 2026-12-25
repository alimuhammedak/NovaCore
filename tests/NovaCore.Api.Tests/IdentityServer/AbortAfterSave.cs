using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NovaCore.Identity.OpenIddict;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// Plays a client that goes away right after its change is saved: once armed, the next save that changes a property of the
/// account aborts the request it runs in, before anything that follows the save.
/// </summary>
public sealed class AbortAfterSave : SaveChangesInterceptor
{
    private readonly Lock _gate = new();
    private (Guid UserId, string Property)? _armed;
    private bool _saving;

    /// <summary>Aborts the request whose save next changes <paramref name="property"/> of <paramref name="userId"/>.</summary>
    public void Arm(Guid userId, string property)
    {
        lock (_gate)
            _armed = (userId, property);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_armed is { } armed && eventData.Context!.ChangeTracker.Entries<ApplicationUser>().Any(entry =>
                    entry.State == EntityState.Modified && entry.Entity.Id == armed.UserId
                    && !Equals(entry.Property(armed.Property).OriginalValue, entry.Property(armed.Property).CurrentValue)))
                (_armed, _saving) = (null, true);
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_saving)
                new HttpContextAccessor().HttpContext!.Abort();
            _saving = false;
        }

        return base.SavedChangesAsync(eventData, result, cancellationToken);
    }
}
