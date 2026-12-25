using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.Abstractions.Identity;
using NovaCore.AspNetCore.Identity;
using NovaCore.Modules.Payments.Authorization;
using NovaCore.Modules.Payments.Domain;
using NovaCore.Modules.Payments.Features;
using NovaCore.Modules.Payments.Infrastructure;
using Xunit;

namespace NovaCore.Api.Tests.Integration;

/// <summary>
/// DECISIONS D-047: a payment belongs to the caller who created it (the token's <c>sub</c>). A caller lists their own
/// payments; <c>payments:read-all</c> lists everyone's. The list is ordered by a <see cref="DateTimeOffset"/>, which
/// SQLite can't translate (R-068), so the filter is tested on its query (<see cref="GetPayments.VisibleTo"/>), against
/// the module's SQLite database.
/// </summary>
public sealed class PaymentOwnershipTests(NovaCoreApiFactory factory) : IClassFixture<NovaCoreApiFactory>
{
    [Fact]
    public async Task A_payment_belongs_to_the_caller_who_created_it()
    {
        var productId = await factory.AddProductAsync(stock: 5);
        var subject = Guid.NewGuid().ToString();
        factory.GrantPermissions(subject, PaymentsPermissions.Create);
        using var client = factory.CreateClientWithClaims(new Claim(NovaClaims.Subject, subject));

        var response = await client.PostAsJsonAsync("/api/v1/payments", new { productId, quantity = 1 }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var paymentId = (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("paymentId").GetGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Equal(subject, await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Payments
            .Where(payment => payment.Id == paymentId)
            .Select(payment => payment.OwnerId)
            .SingleAsync(TestContext.Current.CancellationToken));
    }

    // SQLite keeps any number, so before the check this was a 201 here and a 500 on SQL Server, whose column refuses it.
    [Fact]
    public async Task A_payment_whose_amount_the_column_cannot_hold_is_refused()
    {
        var productId = await factory.AddProductAsync(stock: 5, price: 9999999999999999.99m);
        using var client = factory.CreateClientWithPermissions(PaymentsPermissions.Create);

        var one = await client.PostAsJsonAsync("/api/v1/payments", new { productId, quantity = 1 }, TestContext.Current.CancellationToken);
        var two = await client.PostAsJsonAsync("/api/v1/payments", new { productId, quantity = 2 }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, one.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, two.StatusCode);
        var problem = await two.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Contains("payment.amount_too_large", problem.GetRawText(), StringComparison.Ordinal);
    }

    // The payment is settled later, by the outbox, so the caller comes back to this address for the outcome.
    [Fact]
    public async Task A_created_payment_is_at_the_address_its_answer_names()
    {
        var productId = await factory.AddProductAsync(stock: 5, price: 10m);
        using var client = factory.CreateClientWithPermissions(PaymentsPermissions.Create, PaymentsPermissions.Read);

        var created = await client.PostAsJsonAsync("/api/v1/payments", new { productId, quantity = 2 }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var paymentId = (await created.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("paymentId").GetGuid();
        var response = await client.GetAsync(created.Headers.Location, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payment = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(paymentId, payment.GetProperty("id").GetGuid());
        Assert.Equal(20m, payment.GetProperty("amount").GetDecimal());
    }

    // Another caller's payment answers like one that doesn't exist: a 403 would say that it does.
    [Fact]
    public async Task Another_callers_payment_is_not_found_without_read_all()
    {
        var theirs = await AddPaymentAsync("owner-e");
        using var client = factory.CreateClientWithPermissions(PaymentsPermissions.Read);
        using var auditor = factory.CreateClientWithPermissions(PaymentsPermissions.Read, PaymentsPermissions.ReadAll);

        var refused = await client.GetAsync(new Uri($"/api/v1/payments/{theirs}", UriKind.Relative), TestContext.Current.CancellationToken);
        var unknown = await client.GetAsync(new Uri($"/api/v1/payments/{Guid.NewGuid()}", UriKind.Relative), TestContext.Current.CancellationToken);
        var audited = await auditor.GetAsync(new Uri($"/api/v1/payments/{theirs}", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, audited.StatusCode);
        foreach (var response in new[] { refused, unknown })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            Assert.Equal("payment.not_found", problem.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task A_caller_sees_only_their_own_payments()
    {
        var mine = await AddPaymentAsync("owner-a");
        var theirs = await AddPaymentAsync("owner-b");

        var visible = await VisibleToAsync(new Caller("owner-a"));

        Assert.Contains(mine, visible);
        Assert.DoesNotContain(theirs, visible);
    }

    [Fact]
    public async Task Read_all_sees_every_payment()
    {
        var first = await AddPaymentAsync("owner-c");
        var second = await AddPaymentAsync("owner-d");

        var visible = await VisibleToAsync(new Caller("auditor", PaymentsPermissions.ReadAll));

        Assert.Contains(first, visible);
        Assert.Contains(second, visible);
    }

    [Fact]
    public void Read_all_is_a_declared_permission()
    {
        Assert.Contains(new PaymentsPermissionProvider().GetPermissions(), permission => string.Equals(permission.Name, "payments:read-all", StringComparison.Ordinal));
    }

    private async Task<Guid> AddPaymentAsync(string ownerId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        var payment = new Payment(ownerId, Guid.CreateVersion7(), "Widget", 1, 10m);

        // Not for the dispatcher: no product answers it here.
        payment.ClearDomainEvents();
        payments.Payments.Add(payment);
        await payments.SaveChangesAsync(TestContext.Current.CancellationToken);
        return payment.Id;
    }

    private async Task<List<Guid>> VisibleToAsync(ICurrentUser caller)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await GetPayments.VisibleTo(scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Payments, caller)
            .Select(payment => payment.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private sealed class Caller(string userId, params string[] permissions) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public string? UserId => userId;
        public string? UserName => null;
        public string? Email => null;
        public IReadOnlyCollection<string> Roles => [];
        public IReadOnlyCollection<string> Permissions => permissions;
        public bool IsInRole(string role) => false;
        public bool HasPermission(string permission) => permissions.Contains(permission, StringComparer.Ordinal);
    }
}
