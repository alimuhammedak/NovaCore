using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.Abstractions.Messaging;
using NovaCore.Modules.Catalog.Infrastructure;
using NovaCore.Modules.Payments.Authorization;
using NovaCore.Modules.Payments.Domain;
using Xunit;

namespace NovaCore.Api.Tests.Databases;

/// <summary>
/// The transactional outbox on a real database, the same on every provider, with the Api host's own dispatcher on the
/// real clock: a payment's <c>PaymentCreated</c> is written with the payment, delivered to the Catalog module, whose
/// answer is written with the stock change and delivered back; the retention sweep deletes, in SQL on the
/// <c>(ProcessedOnUtc, Id)</c> index, a processed message older than 7 days with its records and keeps a younger one. A
/// failure whose text the database would refuse (PostgreSQL) is a failed attempt like any other.
/// </summary>
public abstract class OutboxScenarios<TFactory>(TFactory factory) : IClassFixture<TFactory>, IAsyncLifetime
    where TFactory : DatabaseApiFactory
{
    // OutboxDispatcher.ProcessedRetention (internal).
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    protected TFactory Factory { get; } = factory;

    public async ValueTask InitializeAsync() => await Factory.ResetAsync();

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_payment_takes_its_stock_and_completes_through_the_outbox()
    {
        var productId = await Factory.AddProductAsync(stock: 5);
        using var client = Factory.CreateClientWithPermissions(PaymentsPermissions.Create);

        var response = await client.PostAsJsonAsync("/api/v1/payments", new { productId, quantity = 2 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var paymentId = (await response.Content.ReadFromJsonAsync<CreatedPayment>())!.PaymentId;

        // One pass hands PaymentCreated to the Catalog module, a later one hands its answer to the Payments module.
        await UntilAsync(async () => await Factory.PaymentStatusAsync(paymentId) == PaymentStatus.Completed);

        Assert.Equal(PaymentStatus.Completed, await Factory.PaymentStatusAsync(paymentId));
        Assert.Equal(3, await Factory.StockAsync(productId));
    }

    [Fact]
    public async Task The_dispatcher_deletes_the_processed_messages_past_the_retention_with_their_records()
    {
        var now = TimeProvider.System.GetUtcNow();
        var expired = await AddProcessedMessageAsync(now - Retention - TimeSpan.FromHours(1));
        var kept = await AddProcessedMessageAsync(now - Retention + TimeSpan.FromHours(1));

        await UntilAsync(async () => await RecordsAsync(expired) == 0);

        Assert.Equal(0, await RecordsAsync(expired));
        Assert.Equal(0, await MessagesAsync(expired));
        Assert.Equal(1, await RecordsAsync(kept));
        Assert.Equal(1, await MessagesAsync(kept));
    }

    // PostgreSQL refuses a NUL and half a surrogate pair in a text; the failure must still be counted, or the message
    // blocks the ones after it on every pass.
    [Theory]
    [InlineData(UnusualFailure.Nul)]
    [InlineData(UnusualFailure.HalfPair)]
    [InlineData(UnusualFailure.PairAtTheCut)]
    public async Task A_failure_text_the_database_refuses_does_not_block_the_messages_after_it(string failure)
    {
        var failing = new UnusualFailure(failure);
        var next = new UnusualFailure(UnusualFailure.None);
        await AddMessagesAsync(failing, next);

        await UntilAsync(async () => (await DeliveryAsync(next)).ProcessedOnUtc is not null);

        Assert.NotNull((await DeliveryAsync(next)).ProcessedOnUtc);
        var failed = await DeliveryAsync(failing);
        Assert.Null(failed.ProcessedOnUtc);
        // At least one: the next pass on the real clock may have tried it again.
        Assert.InRange(failed.Attempts, 1, 10);
        Assert.StartsWith(typeof(InvalidOperationException).FullName!, failed.Error, StringComparison.Ordinal);
    }

    // The dispatcher's passes run every few seconds on the real clock.
    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        var deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromSeconds(60);
        while (!await condition() && TimeProvider.System.GetUtcNow() < deadline)
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
    }

    // A message processed at processedOnUtc, with one handler's record, as an earlier pass would have left it. Returns
    // the message's key, which its records keep after the message is gone. One transaction, run through the context's
    // execution strategy (SQL Server's retries): the dispatcher's sweep would otherwise delete an expired message before
    // its record is written.
    private async Task<long> AddProcessedMessageAsync(DateTimeOffset processedOnUtc)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var sql = new PortableSql(catalog);
        var cancellation = TestContext.Current.CancellationToken;

        return await catalog.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var eventId = Guid.NewGuid();
            await using var transaction = await catalog.Database.BeginTransactionAsync(cancellation);

            var message = $"INSERT INTO {sql.Table("outbox_messages")} ({sql.Column("EventId")}, {sql.Column("Type")}, " +
                          $"{sql.Column("Content")}, {sql.Column("OccurredOnUtc")}, {sql.Column("ProcessedOnUtc")}, " +
                          $"{sql.Column("Attempts")}) VALUES ({{0}}, {{1}}, {{2}}, {{3}}, {{3}}, 0)";
            await catalog.Database.ExecuteSqlRawAsync(message,
                [eventId, "System.String, System.Private.CoreLib", "\"text\"", processedOnUtc], cancellation);

            var key = $"SELECT {sql.Column("Id")} AS {sql.Column("Value")} FROM {sql.Table("outbox_messages")} " +
                      $"WHERE {sql.Column("EventId")} = {{0}}";
            var messageId = await catalog.Database.SqlQueryRaw<long>(key, eventId).SingleAsync(cancellation);

            var record = $"INSERT INTO {sql.Table("outbox_consumers")} ({sql.Column("MessageId")}, " +
                         $"{sql.Column("Handler")}, {sql.Column("ProcessedOnUtc")}) VALUES ({{0}}, {{1}}, {{2}})";
            await catalog.Database.ExecuteSqlRawAsync(record, [messageId, "Sample.Handler", processedOnUtc], cancellation);

            await transaction.CommitAsync(cancellation);
            return messageId;
        });
    }

    // Waiting messages in the Catalog outbox, saved by one statement, so one pass reads them in this order.
    private async Task AddMessagesAsync(UnusualFailure first, UnusualFailure second)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var sql = new PortableSql(catalog);
        var insert = $"INSERT INTO {sql.Table("outbox_messages")} ({sql.Column("EventId")}, {sql.Column("Type")}, " +
                     $"{sql.Column("Content")}, {sql.Column("OccurredOnUtc")}, {sql.Column("Attempts")}) " +
                     "VALUES ({0}, {4}, {1}, {5}, 0), ({2}, {4}, {3}, {5}, 0)";
        await catalog.Database.ExecuteSqlRawAsync(insert,
            [
                first.EventId, JsonSerializer.Serialize(first), second.EventId, JsonSerializer.Serialize(second),
                $"{typeof(UnusualFailure).FullName}, {typeof(UnusualFailure).Assembly.GetName().Name}",
                TimeProvider.System.GetUtcNow()
            ],
            TestContext.Current.CancellationToken);
    }

    private async Task<Delivery> DeliveryAsync(UnusualFailure saved)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var sql = new PortableSql(catalog);
        var query = $"SELECT {sql.Column("Attempts")}, {sql.Column("Error")}, {sql.Column("ProcessedOnUtc")} " +
                    $"FROM {sql.Table("outbox_messages")} WHERE {sql.Column("EventId")} = {{0}}";
        return await catalog.Database.SqlQueryRaw<Delivery>(query, saved.EventId).SingleAsync(TestContext.Current.CancellationToken);
    }

    // The handler records of the message, read on their own: a record left without its message still counts.
    private Task<int> RecordsAsync(long messageId) => CountAsync(sql =>
        $"FROM {sql.Table("outbox_consumers")} WHERE {sql.Column("MessageId")} = {{0}}", messageId);

    private Task<int> MessagesAsync(long messageId) => CountAsync(sql =>
        $"FROM {sql.Table("outbox_messages")} WHERE {sql.Column("Id")} = {{0}}", messageId);

    // COUNT(*) is an int on SQL Server and a bigint on PostgreSQL; INTEGER is both servers' name for an int.
    private async Task<int> CountAsync(Func<PortableSql, string> from, long messageId)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var sql = new PortableSql(catalog);
        var query = $"SELECT CAST(COUNT(*) AS INTEGER) AS {sql.Column("Value")} {from(sql)}";
        return await catalog.Database.SqlQueryRaw<int>(query, messageId).SingleAsync(TestContext.Current.CancellationToken);
    }

    private sealed record CreatedPayment(Guid PaymentId);

    private sealed record Delivery(int Attempts, string? Error, DateTimeOffset? ProcessedOnUtc);
}

/// <summary>An event whose handler (<see cref="UnusualFailureHandler"/>) fails with a text of the named kind.</summary>
internal sealed record UnusualFailure(string Failure) : DomainEvent
{
    public const string None = "none";
    public const string Nul = "a NUL";
    public const string HalfPair = "half a surrogate pair";
    public const string PairAtTheCut = "a surrogate pair at the cut";
}

/// <summary>Registered by <see cref="DatabaseApiFactory"/>; no module raises its event.</summary>
internal sealed class UnusualFailureHandler : IDomainEventHandler<UnusualFailure>
{
    // What OutboxDispatcher.MaxErrorLength (internal) leaves after "{the exception's type}: ".
    private static readonly int RoomForTheMessage = 2000 - typeof(InvalidOperationException).FullName!.Length - ": ".Length;

    public Task HandleAsync(UnusualFailure domainEvent, CancellationToken cancellationToken = default) =>
        domainEvent.Failure switch
        {
            UnusualFailure.Nul => throw new InvalidOperationException("before\0 after"),
            UnusualFailure.HalfPair => throw new InvalidOperationException("before \uD83D after"),
            UnusualFailure.PairAtTheCut => throw new InvalidOperationException(new string('x', RoomForTheMessage - 1) + "\U0001F600"),
            _ => Task.CompletedTask
        };
}
