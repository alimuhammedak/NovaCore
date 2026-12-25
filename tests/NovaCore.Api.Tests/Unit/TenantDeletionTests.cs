using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.Abstractions.Entities;
using NovaCore.Abstractions.Messaging;
using NovaCore.Abstractions.MultiTenancy;
using NovaCore.Api.Tests.Databases;
using NovaCore.EntityFrameworkCore.Messaging;
using NovaCore.EntityFrameworkCore.MultiTenancy;
using NovaCore.EntityFrameworkCore.Persistence;
using Xunit;

namespace NovaCore.Api.Tests.Unit;

/// <summary>
/// <see cref="TenantData"/> over two module contexts: a message of the tenant still waiting in one module's outbox has a
/// handler that may write to another module, so no message waits once the first rows are gone.
/// </summary>
public sealed class TenantDeletionTests : IDisposable
{
    private readonly SqliteConnection _notes = new("DataSource=:memory:");
    private readonly SqliteConnection _announcements = new("DataSource=:memory:");

    public TenantDeletionTests()
    {
        _notes.Open();
        _announcements.Open();
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _notes.Dispose();
        _announcements.Dispose();
    }

    [Fact]
    public async Task A_message_waiting_in_one_module_cant_bring_rows_back_to_a_module_already_emptied()
    {
        var delivery = new DeliveryAfterCommit();
        await using var services = await CreateServicesAsync(delivery);
        var tenant = Guid.NewGuid();
        await InTenantAsync<NotesDbContext>(services, tenant, context => context.Add(new Note("first")));
        await InTenantAsync<AnnouncementsDbContext>(services, tenant, context => context.Add(new Announcement()));
        // The dispatcher delivers what still waits in the second module as soon as the first one's rows are gone; the
        // handler adds a note.
        delivery.Arm(async () =>
        {
            if (await WaitingMessagesAsync(services) > 0)
                await InTenantAsync<NotesDbContext>(services, tenant, context => context.Add(new Note("from the handler")));
        });

        await services.GetRequiredService<TenantData>().DeleteAsync(tenant, Cancellation);

        Assert.True(delivery.HasRun);
        await using var scope = services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<NotesDbContext>().Notes
            .IgnoreQueryFilters([TenantQueryFilter.Name])
            .AnyAsync(Cancellation));
        Assert.Equal(0, await WaitingMessagesAsync(services));
    }

    private async Task<ServiceProvider> CreateServicesAsync(DeliveryAfterCommit delivery)
    {
        var services = new ServiceCollection()
            .AddModuleDatabase((_, options) => options.UseSqlite(
                options.Options.ContextType == typeof(NotesDbContext) ? _notes : _announcements))
            .AddModuleDbContext<NotesDbContext>("notes", (_, options) => options.AddInterceptors(delivery))
            .AddModuleDbContext<AnnouncementsDbContext>("announcements", (_, _) => { })
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<NotesDbContext>().Database.EnsureCreatedAsync(Cancellation);
        await scope.ServiceProvider.GetRequiredService<AnnouncementsDbContext>().Database.EnsureCreatedAsync(Cancellation);
        return services;
    }

    private static async Task InTenantAsync<TContext>(IServiceProvider services, Guid tenant, Action<TContext> change)
        where TContext : DbContext
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(tenant);
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        change(context);
        await context.SaveChangesAsync(Cancellation);
    }

    private static async Task<int> WaitingMessagesAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AnnouncementsDbContext>().Database
            .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM outbox_messages")
            .SingleAsync(Cancellation);
    }

    /// <summary>Runs the armed work once, right after the context's next transaction commits.</summary>
    private sealed class DeliveryAfterCommit : DbTransactionInterceptor
    {
        private Func<Task>? _work;

        public bool HasRun { get; private set; }

        public void Arm(Func<Task> work) => _work = work;

        public override async Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _work, null) is not { } work)
                return;

            HasRun = true;
            await work();
        }
    }

    private sealed record Announced : DomainEvent;

    private sealed class Announcement : Entity<Guid>, ITenantEntity
    {
        public Announcement() : base(Guid.CreateVersion7()) => Raise(new Announced());

        public Guid TenantId { get; set; }
    }

    private sealed class AnnouncementsDbContext(DbContextOptions<AnnouncementsDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Announcement>().Ignore(announcement => announcement.DomainEvents);
            modelBuilder.AddOutbox();
        }
    }
}
