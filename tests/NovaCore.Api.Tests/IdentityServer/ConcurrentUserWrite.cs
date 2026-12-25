using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NovaCore.Identity.OpenIddict;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// Plays another request writing the account (a failed sign-in counting toward lockout, say) while this one saves it.
/// Once armed, the next save that changes a user's password hash (<see cref="Arm()"/>), or any save of one user
/// (<see cref="Arm(Guid, string?, int)"/>), first gives that user a new concurrency stamp in the database, through the
/// saving context (so inside its transaction, if it has one): the save then fails like one that lost to a concurrent
/// write, on every run.
/// </summary>
public sealed class ConcurrentUserWrite : SaveChangesInterceptor
{
    private readonly Lock _gate = new();
    private int _armed;
    private (Guid UserId, string? Property, int Times)? _armedForUser;

    /// <summary>Makes the next save of a new password lose to a concurrent write of the account.</summary>
    public void Arm() => Volatile.Write(ref _armed, 1);

    /// <summary>
    /// Makes the next <paramref name="times"/> saves of <paramref name="userId"/> lose to a concurrent write: every save
    /// of the user, or only those that change <paramref name="property"/>.
    /// </summary>
    public void Arm(Guid userId, string? property = null, int times = 1)
    {
        lock (_gate)
            _armedForUser = (userId, property, times);
    }

    /// <summary>Takes back what is left of <see cref="Arm(Guid, string?, int)"/>.</summary>
    public void Disarm()
    {
        lock (_gate)
            _armedForUser = null;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var context = eventData.Context!;
        var users = context.ChangeTracker.Entries<ApplicationUser>().Where(entry => entry.State == EntityState.Modified).ToList();
        if (users.Find(entry => Changes(entry, nameof(ApplicationUser.PasswordHash))) is { } withNewPassword
            && Interlocked.Exchange(ref _armed, 0) == 1)
            await WriteAsync(context, withNewPassword.Entity.Id, cancellationToken);
        else if (users.Find(Take) is { } user)
            await WriteAsync(context, user.Entity.Id, cancellationToken);

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    // UserStore.UpdateAsync marks every property modified, so a change shows as a changed value, not a flag.
    private static bool Changes(EntityEntry<ApplicationUser> entry, string property) =>
        !Equals(entry.Property(property).OriginalValue, entry.Property(property).CurrentValue);

    private bool Take(EntityEntry<ApplicationUser> entry)
    {
        lock (_gate)
        {
            if (_armedForUser is not { Times: > 0 } armed || armed.UserId != entry.Entity.Id
                || (armed.Property is { } property && !Changes(entry, property)))
                return false;

            _armedForUser = armed with { Times = armed.Times - 1 };
            return true;
        }
    }

    private static Task<int> WriteAsync(DbContext context, Guid userId, CancellationToken cancellationToken) =>
        context.Set<ApplicationUser>().Where(stored => stored.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(stored => stored.ConcurrencyStamp, Guid.NewGuid().ToString()), cancellationToken);
}
