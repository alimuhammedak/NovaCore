using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using NovaCore.Abstractions.Entities;
using NovaCore.Abstractions.Identity;
using NovaCore.EntityFrameworkCore.Persistence;
using Xunit;

namespace NovaCore.Api.Tests.Unit;

public class AuditableEntityInterceptorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Audit_stamps_come_from_the_injected_clock(bool synchronous)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var options = new DbContextOptionsBuilder<AuditDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(new AuditableEntityInterceptor(new SignedInUser("alice-subject", "alice@example.com"), clock))
            .Options;
        await using var context = new AuditDbContext(options);
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var item = new AuditedItem(Guid.NewGuid()) { Name = "first" };
        context.Items.Add(item);
        await SaveAsync(context, synchronous);
        var created = clock.GetUtcNow();

        clock.Advance(TimeSpan.FromHours(1));
        item.Name = "second";
        await SaveAsync(context, synchronous);

        Assert.Equal(created, item.CreatedAtUtc);
        Assert.Equal(clock.GetUtcNow(), item.ModifiedAtUtc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Audit_stamps_name_the_caller_by_their_subject_not_their_user_name(bool synchronous)
    {
        // The subject never changes and isn't personal data; the identity provider's user name is the email address
        // (DECISIONS D-054 (11), PLAN F7b.7).
        using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var options = new DbContextOptionsBuilder<AuditDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(new AuditableEntityInterceptor(new SignedInUser("alice-subject", "alice@example.com"), TimeProvider.System))
            .Options;
        await using var context = new AuditDbContext(options);
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var item = new AuditedItem(Guid.NewGuid()) { Name = "first" };
        context.Items.Add(item);
        await SaveAsync(context, synchronous);
        item.Name = "second";
        await SaveAsync(context, synchronous);

        Assert.Equal("alice-subject", item.CreatedBy);
        Assert.Equal("alice-subject", item.ModifiedBy);
    }

    [Theory]
    [InlineData("change one")]
    [InlineData("remove one")]
    [InlineData("change an item")]
    [InlineData("add an item")]
    [InlineData("remove an item")]
    public async Task A_save_that_changes_only_an_owned_entity_stamps_its_owner_as_modified(string change)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var options = new DbContextOptionsBuilder<AuditDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(new AuditableEntityInterceptor(new SignedInUser("alice-subject", "alice@example.com"), clock))
            .Options;
        await using var context = new AuditDbContext(options);
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var item = NewItem("changed");
        var untouched = NewItem("untouched");
        context.Items.AddRange(item, untouched);
        await SaveAsync(context, synchronous: false);
        Assert.Null(item.ModifiedAtUtc);
        var created = clock.GetUtcNow();

        clock.Advance(TimeSpan.FromHours(1));
        switch (change)
        {
            case "change one": item.Label!.Text = "other"; break;
            case "remove one": item.Label = null; break;
            case "change an item": item.Parts[0].Text = "other"; break;
            case "add an item": item.Parts.Add(new Part { Text = "second" }); break;
            case "remove an item": item.Parts.Clear(); break;
            default: throw new ArgumentOutOfRangeException(nameof(change), change, "Not a change of this test.");
        }

        await SaveAsync(context, synchronous: false);

        context.ChangeTracker.Clear();
        var saved = await context.Items.ToDictionaryAsync(row => row.Name, StringComparer.Ordinal, TestContext.Current.CancellationToken);
        Assert.Equal(created, saved["changed"].CreatedAtUtc);
        Assert.Equal(clock.GetUtcNow(), saved["changed"].ModifiedAtUtc);
        Assert.Equal("alice-subject", saved["changed"].ModifiedBy);
        Assert.Null(saved["untouched"].ModifiedAtUtc);
    }

    private static AuditedItem NewItem(string name) =>
        new(Guid.NewGuid()) { Name = name, Label = new Label { Text = "first" }, Parts = { new Part { Text = "first" } } };

    // EF Core runs an interceptor's synchronous and asynchronous methods apart, so the stamps need both.
    private static Task<int> SaveAsync(AuditDbContext context, bool synchronous) =>
        synchronous ? Task.FromResult(Save(context)) : context.SaveChangesAsync(TestContext.Current.CancellationToken);

    private static int Save(AuditDbContext context) => context.SaveChanges();

    private sealed class AuditDbContext(DbContextOptions<AuditDbContext> options) : DbContext(options)
    {
        public DbSet<AuditedItem> Items => Set<AuditedItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<AuditedItem>(item =>
            {
                item.OwnsOne(i => i.Label);
                item.OwnsMany(i => i.Parts, part => part.HasKey(p => p.Id));
            });
    }

    private sealed class AuditedItem(Guid id) : AuditableEntity<Guid>(id)
    {
        public string Name { get; set; } = string.Empty;

        public Label? Label { get; set; }

        public IList<Part> Parts { get; } = [];
    }

    private sealed class Label
    {
        public required string Text { get; set; }
    }

    private sealed class Part
    {
        public int Id { get; private set; }

        public required string Text { get; set; }
    }

    private sealed class SignedInUser(string subject, string userName) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public string? UserId => subject;
        public string? UserName => userName;
        public string? Email => null;
        public IReadOnlyCollection<string> Roles => [];
        public IReadOnlyCollection<string> Permissions => [];
        public bool IsInRole(string role) => false;
        public bool HasPermission(string permission) => false;
    }
}
