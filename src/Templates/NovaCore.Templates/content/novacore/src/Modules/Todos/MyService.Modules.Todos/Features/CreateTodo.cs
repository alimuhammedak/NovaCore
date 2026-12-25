using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using MyService.Modules.Todos.Authorization;
using MyService.Modules.Todos.Domain;
using MyService.Modules.Todos.Infrastructure;
using NovaCore.AspNetCore.Authorization;

namespace MyService.Modules.Todos.Features;

/// <summary>
/// A vertical slice: the request with its validation, the response, the route and the handler of "create a todo", in one
/// file. The handler takes its dependencies straight from minimal-API dependency injection; there is no mediator.
/// </summary>
public static class CreateTodo
{
    // The pattern refuses a NUL, which PostgreSQL can't store. It asks for a character that isn't whitespace too: the OpenAPI
    // document shows it in place of the pattern it has for [Required].
    public sealed record Request(
        [property: Required, MaxLength(200)]
        [property: RegularExpression(@"^[\s\u0085]*[^\s\u0000\u0085][^\u0000]*$", ErrorMessage = "The field {0} must not contain a NUL character.")]
        string Title);

    public sealed record Response(Guid Id);

    public static void Map(IEndpointRouteBuilder group) =>
        group.MapPost("/", Handle)
            .WithName("CreateTodo")
            .WithSummary("Create a todo")
            .RequirePermission(TodosPermissions.ItemsWrite)
            .ProducesValidationProblem();

    private static async Task<Created<Response>> Handle(
        Request request,
#if (multitenancy)
        Guid tenant,
#endif
        TodosDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var todo = new Todo(request.Title);

        dbContext.Todos.Add(todo);
        await dbContext.SaveChangesAsync(cancellationToken);

#if (multitenancy)
        return TypedResults.Created($"/api/v1/tenants/{tenant}/todos/{todo.Id}", new Response(todo.Id));
#else
        return TypedResults.Created($"/api/v1/todos/{todo.Id}", new Response(todo.Id));
#endif
    }
}
