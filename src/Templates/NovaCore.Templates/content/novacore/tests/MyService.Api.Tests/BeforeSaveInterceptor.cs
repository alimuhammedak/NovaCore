using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MyService.Api.Tests;

/// <summary>
/// Runs <paramref name="action"/> when a request is about to save, so a test decides what another request does between
/// that request's read and its write.
/// </summary>
internal sealed class BeforeSaveInterceptor(Func<Task> action) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await action();
        return result;
    }
}
