using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// Plays another request writing an account while this one gives it a role. Once armed, each of the next saves that add a
/// member to a role first lets the competing request run to its end, so it loses to that request on every run.
/// </summary>
public sealed class RoleGrantRace : SaveChangesInterceptor
{
    private readonly Lock _gate = new();
    private Func<Guid, Task>? _competitor;
    private int _times;

    /// <summary>
    /// Runs <paramref name="competitor"/>, given the account's id, before each of the next <paramref name="times"/> saves
    /// that give a role.
    /// </summary>
    public void Arm(Func<Guid, Task> competitor, int times = 1)
    {
        lock (_gate)
            (_competitor, _times) = (competitor, times);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var grant = eventData.Context!.ChangeTracker.Entries<IdentityUserRole<Guid>>()
            .FirstOrDefault(entry => entry.State == EntityState.Added);
        if (grant is not null && Take() is { } competitor)
            await competitor(grant.Entity.UserId);

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private Func<Guid, Task>? Take()
    {
        lock (_gate)
            return _times-- > 0 ? _competitor : null;
    }
}
