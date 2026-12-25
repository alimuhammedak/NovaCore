using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.Abstractions.MultiTenancy;
using NovaCore.EntityFrameworkCore.Persistence;
using Xunit;

namespace NovaCore.Api.Tests.Unit;

/// <summary>
/// The write guard on models <c>TenantOwnedEntityScenarios</c> doesn't have: a tenant that is part of a key, which EF Core
/// never updates, and a tenant entity in several tables. The copies are detached ones that claim the scope's tenant.
/// </summary>
public sealed class TenantWriteGuardTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _provider;

    public TenantWriteGuardTests() =>
        _provider = new ServiceCollection()
            .AddModuleDatabase((_, options) => options.UseSqlite(_connection))
            .AddModuleDbContext<OrdersContext>("orders", (_, _) => { })
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync(Cancellation);
        await InScopeAsync(Guid.NewGuid(), context => context.Database.EnsureCreatedAsync(Cancellation));
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_whose_tenant_is_part_of_a_key_changes_nothing_another_tenants_row_owns(bool synchronous)
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        await AddOrderAsync(theirs);

        var copy = await ReadOrderAsync(theirs);
        copy.TenantId = mine;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => RenameLineAsync(mine, copy, synchronous));

        Assert.Equal("first", (await ReadOrderAsync(theirs)).Lines[0].Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_of_the_scopes_own_row_whose_tenant_is_part_of_a_key_is_saved(bool synchronous)
    {
        // Archived: the module's own filter doesn't hide the row from the guard.
        var mine = Guid.NewGuid();
        await AddOrderAsync(mine);

        await RenameLineAsync(mine, await ReadOrderAsync(mine), synchronous);

        Assert.Equal("second", (await ReadOrderAsync(mine)).Lines[0].Text);
    }

    [Fact]
    public async Task A_copy_doesnt_change_another_tenants_row_in_a_derived_types_table()
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        await InScopeAsync(theirs, context =>
        {
            context.Add(new Invoice { Number = "1" });
            return context.SaveChangesAsync(Cancellation);
        });

        var copy = await ReadInvoiceAsync(theirs);
        copy.TenantId = mine;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => InScopeAsync(mine, context =>
        {
            context.Attach(copy);
            copy.Number = "2";
            return context.SaveChangesAsync(Cancellation);
        }));

        Assert.Equal("1", (await ReadInvoiceAsync(theirs)).Number);
    }

    private Task<int> AddOrderAsync(Guid tenant) =>
        InScopeAsync(tenant, context =>
        {
            context.Orders.Add(new Order { Archived = true, Lines = { new OrderLine { Text = "first" } } });
            return context.SaveChangesAsync(Cancellation);
        });

    private Task<Order> ReadOrderAsync(Guid tenant) =>
        InScopeAsync(tenant, context => context.Orders.IgnoreQueryFilters([OrdersContext.Unarchived]).SingleAsync(Cancellation));

    private Task<Invoice> ReadInvoiceAsync(Guid tenant) =>
        InScopeAsync(tenant, context => context.Set<Invoice>().SingleAsync(Cancellation));

    private Task<int> RenameLineAsync(Guid tenant, Order copy, bool synchronous) =>
        InScopeAsync(tenant, context =>
        {
            context.Attach(copy);
            copy.Lines[0].Text = "second";
            return synchronous ? Task.FromResult(Save(context)) : context.SaveChangesAsync(Cancellation);
        });

    // EF Core runs an interceptor's synchronous and asynchronous methods apart, and the guard looks the row up in both.
    private static int Save(OrdersContext context) => context.SaveChanges();

    private async Task<T> InScopeAsync<T>(Guid tenant, Func<OrdersContext, Task<T>> work)
    {
        await using var scope = _provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(tenant);
        return await work(scope.ServiceProvider.GetRequiredService<OrdersContext>());
    }

    private sealed class OrdersContext(DbContextOptions<OrdersContext> options) : DbContext(options)
    {
        public const string Unarchived = "Unarchived";

        public DbSet<Order> Orders => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>(order =>
            {
                order.HasAlternateKey(o => new { o.TenantId, o.Id });
                order.HasQueryFilter(Unarchived, o => !o.Archived);
                order.OwnsMany(o => o.Lines, line => line.HasKey(l => l.Id));
            });
            modelBuilder.Entity<Document>().UseTptMappingStrategy();
            modelBuilder.Entity<Invoice>();
        }
    }

    private sealed class Order : ITenantEntity
    {
        public Guid Id { get; init; } = Guid.CreateVersion7();

        public Guid TenantId { get; set; }

        public bool Archived { get; init; }

        public IList<OrderLine> Lines { get; } = [];
    }

    private sealed class OrderLine
    {
        public int Id { get; init; }

        public required string Text { get; set; }
    }

    private class Document : ITenantEntity
    {
        public Guid Id { get; init; } = Guid.CreateVersion7();

        public Guid TenantId { get; set; }
    }

    private sealed class Invoice : Document
    {
        public required string Number { get; set; }
    }
}
