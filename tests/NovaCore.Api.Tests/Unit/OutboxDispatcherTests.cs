using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NovaCore.Abstractions.Entities;
using NovaCore.Abstractions.Messaging;
using NovaCore.Abstractions.MultiTenancy;
using NovaCore.Api.Tests.IdentityServer;
using NovaCore.EntityFrameworkCore.Messaging;
using NovaCore.EntityFrameworkCore.Persistence;
using Xunit;

namespace NovaCore.Api.Tests.Unit;

/// <summary>
/// PLAN F4a.2: the outbox dispatcher hands every saved event to each of its handlers once. It records every handler
/// that finished (<c>outbox_consumers</c>, keyed by the message), retries the others on later passes, gives up after ten
/// attempts and opens no transaction of its own, so it works under a retrying execution strategy. PLAN F4c.7: a processed
/// message is deleted, with its handlers' records, once it is older than the retention. PLAN F7b.5: a handler runs in the
/// tenant of the scope that saved the event, and its span continues the trace that saved it. The clock is a
/// <see cref="FakeTimeProvider"/>: the dispatcher runs a pass when the host starts and whenever the clock moves past the
/// polling interval.
/// </summary>
public sealed class OutboxDispatcherTests : IAsyncDisposable
{
    private static readonly TimeSpan NextPass = TimeSpan.FromMinutes(1);

    // OutboxDispatcher.ProcessedRetention, which is internal to NovaCore.EntityFrameworkCore.
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    // A named in-memory database that every connection with this name shares; this open connection keeps it alive (no
    // pooling, so nothing else does). The dispatcher, the test and the handlers use their own connections: a
    // SqliteConnection isn't thread-safe (R-069).
    private readonly SqliteConnection _database =
        new($"Data Source=outbox-dispatcher-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly HandlerLog _log = new();

    public OutboxDispatcherTests() => _database.Open();

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task A_message_is_handled_once()
    {
        void Handlers(IServiceCollection services) =>
            services.AddScoped<IDomainEventHandler<OrderPlaced>, RecordingHandler>();

        Guid first, second;
        using (var host = await CreateHostAsync(Handlers))
        {
            first = await SaveOrderAsync(host);
            await host.StartAsync(TestContext.Current.CancellationToken);
            await WaitUntilAsync(async () => (await MessageAsync(first)).ProcessedOnUtc is not null);

            // Each later pass shows up as the next saved event being handled.
            second = await SaveOrderAsync(host);
            _clock.Advance(NextPass);
            await WaitUntilAsync(async () => (await MessageAsync(second)).ProcessedOnUtc is not null);
            await host.StopAsync(TestContext.Current.CancellationToken);
        }

        // A host started over the same database does not hand the handled events over again.
        using var restarted = await CreateHostAsync(Handlers);
        var third = await SaveOrderAsync(restarted);
        await restarted.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => (await MessageAsync(third)).ProcessedOnUtc is not null);
        await restarted.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [(nameof(RecordingHandler), first), (nameof(RecordingHandler), second), (nameof(RecordingHandler), third)],
            _log.Calls);
    }

    [Fact]
    public async Task A_failed_handler_is_retried_without_running_the_handlers_that_succeeded_again()
    {
        using var host = await CreateHostAsync(services => services
            .AddScoped<IDomainEventHandler<OrderPlaced>, RecordingHandler>()
            .AddScoped<IDomainEventHandler<OrderPlaced>, FailsOnceHandler>());
        var placed = await SaveOrderAsync(host);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => (await MessageAsync(placed)).Attempts == 1);
        _clock.Advance(NextPass);
        await WaitUntilAsync(async () => (await MessageAsync(placed)).ProcessedOnUtc is not null);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [(nameof(RecordingHandler), placed), (nameof(FailsOnceHandler), placed), (nameof(FailsOnceHandler), placed)],
            _log.Calls);
        Assert.Equal(
            [typeof(FailsOnceHandler).FullName!, typeof(RecordingHandler).FullName!],
            (await ConsumersAsync(placed)).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_message_that_keeps_failing_is_left_for_inspection_after_ten_attempts()
    {
        using var host = await CreateHostAsync(services =>
            services.AddScoped<IDomainEventHandler<OrderPlaced>, AlwaysFailsHandler>());
        var poisoned = await SaveOrderAsync(host);

        // Keep the passes coming (one advance can make two: ticks during a pass are kept) until the attempts run out.
        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () =>
        {
            _clock.Advance(NextPass);
            return (await MessageAsync(poisoned)).Attempts == 10;
        });

        // Later passes, marked by the next event's first attempt, leave the poisoned message alone.
        var next = await SaveOrderAsync(host);
        await WaitUntilAsync(async () =>
        {
            _clock.Advance(NextPass);
            return (await MessageAsync(next)).Attempts >= 1;
        });
        await host.StopAsync(TestContext.Current.CancellationToken);

        var message = await MessageAsync(poisoned);
        Assert.Equal(10, message.Attempts);
        Assert.Null(message.ProcessedOnUtc);
        Assert.Contains(AlwaysFailsHandler.Failure, message.Error, StringComparison.Ordinal);
        Assert.Equal(10, _log.Calls.Count(call => call.EventId == poisoned));
    }

    // Why a NUL must go is PostgreSQL's rule (OutboxScenarios); SQLite shows the text that is stored.
    [Fact]
    public async Task A_failure_text_is_stored_without_its_NULs()
    {
        using var host = await CreateHostAsync(services =>
            services.AddScoped<IDomainEventHandler<OrderPlaced>, NulFailureHandler>());
        var placed = await SaveOrderAsync(host);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => (await MessageAsync(placed)).Attempts == 1);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal("System.InvalidOperationException: before after", (await MessageAsync(placed)).Error);
    }

    // The rows below are aged by their timestamps, not by advancing the clock: FakeTimeProvider fires a periodic timer
    // once per period it advances over, and the dispatcher's 5-second timer would fire 120,000 times in 7 days.
    [Fact]
    public async Task A_processed_message_is_deleted_with_its_records_once_the_retention_has_passed()
    {
        using var host = await CreateHostAsync(services =>
            services.AddScoped<IDomainEventHandler<OrderPlaced>, RecordingHandler>());
        var now = _clock.GetUtcNow();
        var expired = await AddProcessedMessageAsync(now - Retention - TimeSpan.FromMinutes(1), "ExpiredHandler");
        var kept = await AddProcessedMessageAsync(now - Retention + TimeSpan.FromMinutes(1), "KeptHandler");
        var delivered = await SaveOrderAsync(host);

        // The pass at startup delivers the new message, then sweeps.
        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => !await MessageExistsAsync(expired));
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["KeptHandler"], await ConsumersAsync(kept));
        Assert.Equal([typeof(RecordingHandler).FullName!], await ConsumersAsync(delivered));
        Assert.Equal(2, await ConsumerCountAsync());   // the expired message's record went with it
    }

    [Fact]
    public async Task A_message_processed_late_does_not_hold_back_the_expired_ones_after_it()
    {
        using var host = await CreateHostAsync(services =>
            services.AddScoped<IDomainEventHandler<OrderPlaced>, RecordingHandler>());
        var now = _clock.GetUtcNow();
        // The lowest Id, processed just now (as after retries). The sweep goes by processing time, so it neither stops at this
        // message nor keeps the 50 expired ones after it, one full batch and an empty one.
        var late = await AddProcessedMessageAsync(now - TimeSpan.FromMinutes(1), "LateHandler");
        for (var i = 0; i < 50; i++)
            await AddProcessedMessageAsync(now - Retention - TimeSpan.FromDays(1), "ExpiredHandler");
        await SaveOrderAsync(host);

        // One pass, the one at startup, takes all 50.
        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => await ConsumerCountAsync() == 2);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["LateHandler"], await ConsumersAsync(late));
    }

    [Fact]
    public async Task A_message_left_for_inspection_is_kept_whatever_its_age()
    {
        using var host = await CreateHostAsync(services =>
            services.AddScoped<IDomainEventHandler<OrderPlaced>, RecordingHandler>());
        var poisoned = Guid.CreateVersion7();
        await using (var context = CreateContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                "INSERT INTO outbox_messages (EventId, Type, Content, OccurredOnUtc, Attempts, Error) VALUES ({0}, {1}, {2}, {3}, 10, 'failed')",
                [poisoned, "System.String, System.Private.CoreLib", "\"text\"", _clock.GetUtcNow() - TimeSpan.FromDays(30)],
                TestContext.Current.CancellationToken);
        }
        var delivered = await SaveOrderAsync(host);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => (await MessageAsync(delivered)).ProcessedOnUtc is not null);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(10, (await MessageAsync(poisoned)).Attempts);
    }

    [Fact]
    public async Task A_handler_registered_twice_runs_once()
    {
        using var host = await CreateHostAsync(services => services
            .AddScoped<IDomainEventHandler<OrderPlaced>, RecordingHandler>()
            .AddScoped<IDomainEventHandler<OrderPlaced>, RecordingHandler>());
        var placed = await SaveOrderAsync(host);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => (await MessageAsync(placed)).ProcessedOnUtc is not null);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal([(nameof(RecordingHandler), placed)], _log.Calls);
        Assert.Equal(0, (await MessageAsync(placed)).Attempts);
    }

    [Fact]
    public async Task A_handler_whose_name_does_not_fit_its_record_is_not_run()
    {
        // Without a record, every retry would run it again.
        var handlerType = typeof(GenericHandler<AMarkerWhoseNameMakesTheClosedGenericHandlerNameLongerThanTheTwoHundredFiftySixCharactersItsRecordKeeps>);
        Assert.True(handlerType.FullName!.Length > 256);
        using var host = await CreateHostAsync(services =>
            services.AddScoped(typeof(IDomainEventHandler<OrderPlaced>), handlerType));
        var placed = await SaveOrderAsync(host);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => (await MessageAsync(placed)).Attempts == 1);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_log.Calls);
        Assert.Contains("256", (await MessageAsync(placed)).Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stopping_the_host_during_a_delivery_does_not_fault_the_dispatcher()
    {
        using var host = await CreateHostAsync(services =>
            services.AddScoped<IDomainEventHandler<OrderPlaced>, FailsWhenStoppedHandler>());
        await SaveOrderAsync(host);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Task.FromResult(_log.Calls.Count == 1));
        await host.StopAsync(TestContext.Current.CancellationToken);

        var dispatcher = host.Services.GetServices<IHostedService>().OfType<BackgroundService>().Single();
        Assert.False(dispatcher.ExecuteTask!.IsFaulted, dispatcher.ExecuteTask.Exception?.ToString());
    }

    [Fact]
    public async Task Events_without_handlers_are_marked_as_processed()
    {
        using var host = await CreateHostAsync(_ => { });
        var placed = await SaveOrderAsync(host);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => (await MessageAsync(placed)).ProcessedOnUtc is not null);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, (await MessageAsync(placed)).Attempts);
        Assert.Empty(await ConsumersAsync(placed));
    }

    [Fact]
    public async Task A_message_whose_type_is_not_a_domain_event_is_a_failed_attempt()
    {
        using var host = await CreateHostAsync(_ => { });
        var eventId = Guid.CreateVersion7();
        await using (var context = CreateContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                "INSERT INTO outbox_messages (EventId, Type, Content, OccurredOnUtc, Attempts) VALUES ({0}, {1}, {2}, {3}, 0)",
                [eventId, "System.String, System.Private.CoreLib", "\"text\"", _clock.GetUtcNow()],
                TestContext.Current.CancellationToken);
        }

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => (await MessageAsync(eventId)).Attempts == 1);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Contains("System.String", (await MessageAsync(eventId)).Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_works_under_a_retrying_execution_strategy()
    {
        // Recording a finished handler fails once with an error the strategy retries: the handler must not run again.
        var failOnce = new FailFirstConsumerInsert();
        using var host = await CreateHostAsync(
            services => services.AddScoped<IDomainEventHandler<OrderPlaced>, RecordingHandler>(),
            sqlite => sqlite.ExecutionStrategy(dependencies => new RetryingStrategy(dependencies)),
            failOnce);
        var placed = await SaveOrderAsync(host);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(async () => (await MessageAsync(placed)).ProcessedOnUtc is not null);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(failOnce.Failed);
        Assert.Equal([(nameof(RecordingHandler), placed)], _log.Calls);
        Assert.Equal([typeof(RecordingHandler).FullName!], await ConsumersAsync(placed));
    }

    // Deleting the expired messages is housekeeping: while it fails, the events still go out on every tick.
    [Fact]
    public async Task A_failing_cleanup_does_not_delay_the_next_event()
    {
        var cleanup = new CleanupFailure { Fails = true };
        using var log = new LogCapture();
        using var host = await CreateHostAsync(
            services => services
                .AddScoped<IDomainEventHandler<OrderPlaced>, RecordingHandler>()
                .AddLogging(logging => logging.AddProvider(log)),
            sqlite: null,
            cleanup);
        var expired = await AddProcessedMessageAsync(_clock.GetUtcNow() - Retention - TimeSpan.FromMinutes(1), "ExpiredHandler");

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Task.FromResult(cleanup.Failures == 1));
        var placed = await SaveOrderAsync(host);
        _clock.Advance(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(async () => (await MessageAsync(placed)).ProcessedOnUtc is not null);
        await WaitUntilAsync(() => Task.FromResult(cleanup.Failures == 2));

        // The next pass tries it again.
        Assert.True(await MessageExistsAsync(expired));
        cleanup.Fails = false;
        _clock.Advance(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(async () => !await MessageExistsAsync(expired));
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, log.Messages.Count(message =>
            message.StartsWith("Deleting the expired messages of the ShopDbContext outbox failed.", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_context_whose_pass_fails_backs_off_until_a_pass_succeeds()
    {
        // No messages: each pass is one read of each outbox. The shop's is read first, so once the stock's read shows up,
        // the shop's part of that pass is over.
        var shop = new PassProbe(_clock) { Fails = true };
        var stock = new PassProbe(_clock);
        using var host = await CreateHostAsync(
            services => services.AddModuleDbContext<StockDbContext>("stock", (_, options) => options.AddInterceptors(stock)),
            sqlite: null,
            shop);
        var ticks = 0;
        async Task RunPassesUntilAsync(int second)
        {
            for (; ticks < second / 5; ticks++)
            {
                _clock.Advance(TimeSpan.FromSeconds(5));
                await WaitUntilAsync(() => Task.FromResult(stock.Seconds.Count == ticks + 2));
            }
        }

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Task.FromResult(stock.Seconds.Count == 1));
        await RunPassesUntilAsync(second: 190);
        shop.Fails = false;
        await RunPassesUntilAsync(second: 260);
        shop.Fails = true;
        await RunPassesUntilAsync(second: 295);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                0, 10, 30, 70, 130, 190,   // waits of 10, 20 and 40 seconds, then a minute each
                250, 255, 260,             // the first success brings the normal interval back
                265, 275, 295              // a later failure starts over
            ],
            shop.Seconds);
        Assert.Equal(Enumerable.Range(0, 60).Select(tick => tick * 5), stock.Seconds);
    }

    [Fact]
    public async Task A_handler_runs_in_the_tenant_of_the_scope_that_saved_the_event_or_in_none()
    {
        var contexts = new HandlerContexts();
        using var host = await CreateHostAsync(services => services
            .AddSingleton(contexts)
            .AddScoped<IDomainEventHandler<OrderPlaced>, ContextRecordingHandler>());
        var tenant = Guid.NewGuid();
        var inTenant = await SaveOrderAsync(host, tenant);
        var inNone = await SaveOrderAsync(host);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Task.FromResult(contexts.Has(inTenant) && contexts.Has(inNone)));
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(tenant, contexts.Of(inTenant).Tenant);
        Assert.Null(contexts.Of(inNone).Tenant);
    }

    [Fact]
    public async Task A_handlers_span_continues_the_trace_that_saved_the_event()
    {
        using var listener = ListenToTheOutbox();
        var contexts = new HandlerContexts();
        using var host = await CreateHostAsync(services => services
            .AddSingleton(contexts)
            .AddScoped<IDomainEventHandler<OrderPlaced>, ContextRecordingHandler>());
        using var request = new Activity("request");
        request.SetIdFormat(ActivityIdFormat.W3C).Start();
        var saving = request.Context;
        var traced = await SaveOrderAsync(host);
        request.Stop();
        var untraced = await SaveOrderAsync(host);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Task.FromResult(contexts.Has(traced) && contexts.Has(untraced)));
        await host.StopAsync(TestContext.Current.CancellationToken);

        var span = contexts.Of(traced).Span!;
        Assert.Equal(OutboxActivitySource, span.Source);
        Assert.Equal(ActivityKind.Consumer, span.Kind);
        Assert.Equal(saving.TraceId, span.TraceId);
        Assert.Equal(saving.SpanId, span.ParentSpanId);
        Assert.Contains(span.Links, link => link.TraceId == saving.TraceId && link.SpanId == saving.SpanId);

        // Nothing to continue: the span starts a trace of its own.
        var root = contexts.Of(untraced).Span!;
        Assert.Equal(default, root.ParentSpanId);
        Assert.Empty(root.Links);
    }

    private async Task<IHost> CreateHostAsync(
        Action<IServiceCollection> registerHandlers,
        Action<SqliteDbContextOptionsBuilder>? sqlite = null,
        params IInterceptor[] interceptors)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddSingleton(_log);
        builder.AddCorePersistence();
        builder.Services
            .AddModuleDatabase((_, options) => options
                .UseSqlite(_database.ConnectionString, sqlite)
                .ReplaceService<IModelCustomizer, UtcTicksModelCustomizer>())
            .AddModuleDbContext<ShopDbContext>("shop", (_, options) => options.AddInterceptors(interceptors));
        registerHandlers(builder.Services);
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateScopes = true }));

        var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ShopDbContext>().Database
            .EnsureCreatedAsync(TestContext.Current.CancellationToken);

        return host;
    }

    private static async Task<Guid> SaveOrderAsync(IHost host, Guid? tenant = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        if (tenant is { } id)
            scope.ServiceProvider.GetRequiredService<TenantContext>().Use(id);

        var context = scope.ServiceProvider.GetRequiredService<ShopDbContext>();
        var order = new Order(Guid.CreateVersion7());
        var eventId = order.DomainEvents.Single().EventId;
        context.Add(order);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return eventId;
    }

    private ShopDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<ShopDbContext>()
            .UseSqlite(_database.ConnectionString)
            .ReplaceService<IModelCustomizer, UtcTicksModelCustomizer>()
            .Options);

    private async Task<OutboxRow> MessageAsync(Guid eventId)
    {
        await using var context = CreateContext();
        return await context.Database
            .SqlQueryRaw<OutboxRow>(
                "SELECT EventId, Attempts, Error, ProcessedOnUtc FROM outbox_messages WHERE EventId = {0}", eventId)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    // A message processed at processedOnUtc, with one handler's record, as an earlier pass would have left it.
    private async Task<Guid> AddProcessedMessageAsync(DateTimeOffset processedOnUtc, string handler)
    {
        var eventId = Guid.CreateVersion7();
        await using var context = CreateContext();
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO outbox_messages (EventId, Type, Content, OccurredOnUtc, ProcessedOnUtc, Attempts) VALUES ({0}, {1}, {2}, {3}, {3}, 0)",
            [eventId, "System.String, System.Private.CoreLib", "\"text\"", processedOnUtc.UtcTicks],
            TestContext.Current.CancellationToken);
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO outbox_consumers (MessageId, Handler, ProcessedOnUtc) SELECT Id, {1}, {2} FROM outbox_messages WHERE EventId = {0}",
            [eventId, handler, processedOnUtc.UtcTicks],
            TestContext.Current.CancellationToken);
        return eventId;
    }

    private async Task<bool> MessageExistsAsync(Guid eventId)
    {
        await using var context = CreateContext();
        return await context.Database
            .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM outbox_messages WHERE EventId = {0}", eventId)
            .SingleAsync(TestContext.Current.CancellationToken) == 1;
    }

    // A handler's record belongs to the message row (MessageId), not to the event id.
    private async Task<List<string>> ConsumersAsync(Guid eventId)
    {
        await using var context = CreateContext();
        return await context.Database
            .SqlQueryRaw<string>(
                "SELECT c.Handler AS Value FROM outbox_consumers c JOIN outbox_messages m ON m.Id = c.MessageId WHERE m.EventId = {0}",
                eventId)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private async Task<int> ConsumerCountAsync()
    {
        await using var context = CreateContext();
        return await context.Database
            .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM outbox_consumers")
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    // The dispatcher runs in the background: poll its visible effect until it shows up.
    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await condition())
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
    }

    // The ActivitySource the dispatcher starts a handler's span from, which the test listens to.
    private const string OutboxActivitySource = "NovaCore.EntityFrameworkCore";

    private static ActivityListener ListenToTheOutbox()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => string.Equals(source.Name, OutboxActivitySource, StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private sealed record OrderPlaced(Guid OrderId) : DomainEvent;

    // ProcessedOnUtc in UTC ticks, as the test databases store it (UtcTicksModelCustomizer).
    private sealed record OutboxRow(Guid EventId, int Attempts, string? Error, long? ProcessedOnUtc);

    private sealed class Order : Entity<Guid>
    {
        // EF Core's materialization ctor.
        private Order() { }

        public Order(Guid id) : base(id) => Raise(new OrderPlaced(id));
    }

    private sealed class ShopDbContext(DbContextOptions<ShopDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>().Ignore(order => order.DomainEvents);
            modelBuilder.AddOutbox();
        }
    }

    // A second module context over the same database: it reads the same outbox table.
    private sealed class StockDbContext(DbContextOptions<StockDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddOutbox();
    }

    // Records when a context's outbox was read, in seconds since the test began, and plays its database's outage.
    private sealed class PassProbe(TimeProvider clock) : DbCommandInterceptor
    {
        private readonly DateTimeOffset _start = clock.GetUtcNow();
        private volatile bool _fails;

        public bool Fails
        {
            get => _fails;
            set => _fails = value;
        }

        public ConcurrentQueue<int> Seconds { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Seconds.Enqueue((int)(clock.GetUtcNow() - _start).TotalSeconds);
            return Fails
                ? throw new InvalidOperationException("The database is unreachable.")
                : base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    // Fails the statements that delete outbox messages while the rest of the database works.
    private sealed class CleanupFailure : DbCommandInterceptor
    {
        private volatile bool _fails;
        private int _failures;

        public bool Fails
        {
            get => _fails;
            set => _fails = value;
        }

        public int Failures => Volatile.Read(ref _failures);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!Fails || !command.CommandText.StartsWith("DELETE FROM", StringComparison.Ordinal))
                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);

            Interlocked.Increment(ref _failures);
            throw new InvalidOperationException("The delete timed out.");
        }
    }

    // Every handler call, in order, across hosts.
    private sealed class HandlerLog
    {
        private readonly Lock _gate = new();
        private readonly List<(string Handler, Guid EventId)> _calls = [];

        public IReadOnlyList<(string Handler, Guid EventId)> Calls
        {
            get
            {
                lock (_gate)
                    return [.. _calls];
            }
        }

        public int Record(string handler, Guid eventId)
        {
            lock (_gate)
            {
                _calls.Add((handler, eventId));
                return _calls.Count(call => call == (handler, eventId));
            }
        }
    }

    private sealed class RecordingHandler(HandlerLog log) : IDomainEventHandler<OrderPlaced>
    {
        public Task HandleAsync(OrderPlaced domainEvent, CancellationToken cancellationToken = default)
        {
            log.Record(nameof(RecordingHandler), domainEvent.EventId);
            return Task.CompletedTask;
        }
    }

    private sealed class FailsOnceHandler(HandlerLog log) : IDomainEventHandler<OrderPlaced>
    {
        public Task HandleAsync(OrderPlaced domainEvent, CancellationToken cancellationToken = default) =>
            log.Record(nameof(FailsOnceHandler), domainEvent.EventId) == 1
                ? throw new InvalidOperationException("The first delivery fails.")
                : Task.CompletedTask;
    }

    private sealed class AlwaysFailsHandler(HandlerLog log) : IDomainEventHandler<OrderPlaced>
    {
        public const string Failure = "This handler always fails.";

        public Task HandleAsync(OrderPlaced domainEvent, CancellationToken cancellationToken = default)
        {
            log.Record(nameof(AlwaysFailsHandler), domainEvent.EventId);
            throw new InvalidOperationException(Failure);
        }
    }

    private sealed class NulFailureHandler : IDomainEventHandler<OrderPlaced>
    {
        public Task HandleAsync(OrderPlaced domainEvent, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("before\0 after");
    }

    // A closed generic handler's full name carries its type argument's assembly-qualified name, version included.
    private sealed class GenericHandler<TMarker>(HandlerLog log) : IDomainEventHandler<OrderPlaced>
    {
        public Task HandleAsync(OrderPlaced domainEvent, CancellationToken cancellationToken = default)
        {
            log.Record(nameof(GenericHandler<TMarker>), domainEvent.EventId);
            return Task.CompletedTask;
        }
    }

    private sealed class AMarkerWhoseNameMakesTheClosedGenericHandlerNameLongerThanTheTwoHundredFiftySixCharactersItsRecordKeeps;

    // Waits for the host to stop, then fails with an exception of its own, as a library cut short might.
    private sealed class FailsWhenStoppedHandler(HandlerLog log) : IDomainEventHandler<OrderPlaced>
    {
        public async Task HandleAsync(OrderPlaced domainEvent, CancellationToken cancellationToken = default)
        {
            log.Record(nameof(FailsWhenStoppedHandler), domainEvent.EventId);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException exception)
            {
                throw new InvalidOperationException("The delivery was cut short.", exception);
            }
        }
    }

    // The tenant and the span a handler ran in, by event.
    private sealed class HandlerContexts
    {
        private readonly ConcurrentDictionary<Guid, (Guid? Tenant, SpanSeen? Span)> _seen = new();

        public bool Has(Guid eventId) => _seen.ContainsKey(eventId);

        public (Guid? Tenant, SpanSeen? Span) Of(Guid eventId) => _seen[eventId];

        public void Record(Guid eventId, Guid? tenant, Activity? span) =>
            _seen[eventId] = (tenant, span is null
                ? null
                : new SpanSeen(span.Source.Name, span.Kind, span.TraceId, span.ParentSpanId, [.. span.Links.Select(link => link.Context)]));
    }

    private sealed record SpanSeen(
        string Source, ActivityKind Kind, ActivityTraceId TraceId, ActivitySpanId ParentSpanId, ActivityContext[] Links);

    private sealed class ContextRecordingHandler(TenantContext tenant, HandlerContexts contexts) : IDomainEventHandler<OrderPlaced>
    {
        public Task HandleAsync(OrderPlaced domainEvent, CancellationToken cancellationToken = default)
        {
            contexts.Record(domainEvent.EventId, tenant.TenantId, Activity.Current);
            return Task.CompletedTask;
        }
    }

    // Retries only the error the interceptor below raises, straight away.
    private sealed class RetryingStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, maxRetryCount: 3, maxRetryDelay: TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is TransientException;
    }

    private sealed class TransientException() : Exception("A transient failure.");

    private sealed class FailFirstConsumerInsert : DbCommandInterceptor
    {
        private int _failed;

        public bool Failed => Volatile.Read(ref _failed) == 1;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            FailOnce(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            FailOnce(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void FailOnce(DbCommand command)
        {
            if (command.CommandText.Contains("INSERT INTO \"outbox_consumers\"", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _failed, 1) == 0)
                throw new TransientException();
        }
    }
}
