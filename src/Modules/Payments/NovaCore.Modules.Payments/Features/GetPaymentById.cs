using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using NovaCore.Abstractions.Identity;
using NovaCore.Abstractions.Results;
using NovaCore.AspNetCore.Authorization;
using NovaCore.AspNetCore.Http;
using NovaCore.Modules.Payments.Authorization;
using NovaCore.Modules.Payments.Infrastructure;
using NovaCore.Modules.Payments.Mapping;

namespace NovaCore.Modules.Payments.Features;

/// <summary>
/// One payment, at the address <see cref="CreatePayment"/> answers with: a pending payment settles later, and this is where
/// its caller reads the outcome. Somebody else's payment is a 404 without <c>payments:read-all</c>, like an unknown one, so
/// the answer doesn't say that it exists.
/// </summary>
public static class GetPaymentById
{
    public static void Map(IEndpointRouteBuilder group) =>
        group.MapGet("/{id:guid}", Handle)
            .WithName("GetPaymentById")
            .WithSummary("Get your payment by id, or anyone's with payments:read-all")
            .RequirePermission(PaymentsPermissions.Read)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<Results<Ok<PaymentDto>, ProblemHttpResult>> Handle(
        Guid id,
        PaymentsDbContext dbContext,
        ICurrentUser currentUser,
        CancellationToken cancellationToken)
    {
        var payment = await GetPayments.VisibleTo(dbContext.Payments.AsNoTracking(), currentUser)
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

        var result = payment is null
            ? Result.Failure<PaymentDto>(Error.NotFound("payment.not_found", $"Payment '{id}' was not found."))
            : Result.Success(PaymentMapper.ToDto(payment));

        return result.ToHttpResult();
    }
}
