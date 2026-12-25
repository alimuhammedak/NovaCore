using Microsoft.EntityFrameworkCore.Diagnostics;

namespace NovaCore.Api.Tests.Databases;

/// <summary>
/// Plays a concurrent change of the tenancy store: once armed, the next save there first runs the given work, in its own
/// scope and connection, to its end. So the work lands between the save's reads and its write, on every run.
/// </summary>
public sealed class TenancyStoreRace : SaveChangesInterceptor
{
    private Func<Task>? _competing;

    /// <summary>Runs <paramref name="competing"/> before the next save; its own saves run as usual.</summary>
    public void RunBeforeNextSave(Func<Task> competing) => Volatile.Write(ref _competing, competing);

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _competing, null) is { } competing)
            await competing();

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}
