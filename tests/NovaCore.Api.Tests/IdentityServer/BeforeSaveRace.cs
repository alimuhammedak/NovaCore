using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// Plays another request between this one's read and its save. Once armed, the next save with a change that
/// <paramref name="matches"/> starts the competing work first and waits until it is done, or until <paramref name="maxWait"/>
/// has passed: work that waits for a lock this request holds goes on after it.
/// </summary>
public sealed class BeforeSaveRace(Func<EntityEntry, bool> matches, TimeSpan? maxWait = null) : SaveChangesInterceptor
{
    private Func<Task>? _competitor;

    public void Arm(Func<Task> competitor) => Volatile.Write(ref _competitor, competitor);

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context!.ChangeTracker.Entries().Any(matches) && Interlocked.Exchange(ref _competitor, null) is { } competitor)
        {
            var work = competitor();
            if (maxWait is { } wait)
                await Task.WhenAny(work, Task.Delay(wait, cancellationToken));
            else
                await work;
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}
