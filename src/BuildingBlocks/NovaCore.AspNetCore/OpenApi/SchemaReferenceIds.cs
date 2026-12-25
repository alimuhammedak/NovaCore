using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.OpenApi;

namespace NovaCore.AspNetCore.OpenApi;

/// <summary>
/// Names the schema of a type nested in a public type after the declaring types too (<c>CreatePayment.Request</c> is
/// <c>CreatePaymentRequest</c>). The default names a schema after the type alone, so the vertical slices' nested
/// <c>Request</c> and <c>Response</c> records (a feature is a public static class) of different features shared one
/// schema, and an operation was documented with another feature's body (S-20). A type nested in an internal class (the
/// identity provider's endpoint classes, whose records carry names of their own) and every other type keep the default
/// name, so their schemas don't change.
/// <para>
/// Two types whose names still come out the same (a top-level <c>CreateTodoRequest</c> and <c>CreateTodo.Request</c>, or
/// types of two namespaces) would share one schema again, so the first keeps the name and the next gets a number after it.
/// An instance serves one document, whose generation asks for its types in the endpoints' order every time; the first
/// type to ask is therefore the same one in every process, concurrent requests for the document included.
/// </para>
/// </summary>
internal sealed class SchemaReferenceIds
{
    private readonly ConcurrentDictionary<string, Type> _types = new(StringComparer.Ordinal);

    public string? Create(JsonTypeInfo jsonTypeInfo)
    {
        var id = OpenApiOptions.CreateDefaultSchemaReferenceId(jsonTypeInfo);
        if (id is null)
            return null;

        for (var type = jsonTypeInfo.Type; type.IsNestedPublic && type.DeclaringType is { IsVisible: true } outer; type = outer)
            id = WithoutArity(outer.Name) + id;

        // A nullable value type has the schema of its type.
        var named = Nullable.GetUnderlyingType(jsonTypeInfo.Type) ?? jsonTypeInfo.Type;
        var unique = id;
        for (var number = 2; _types.GetOrAdd(unique, named) != named; number++)
            unique = string.Create(CultureInfo.InvariantCulture, $"{id}{number}");

        return unique;
    }

    // A generic type's name ends in `1, its number of type parameters, and a schema's name can't hold a backtick; the
    // default name of the nested type already names the type arguments.
    private static string WithoutArity(string name) =>
        name.IndexOf('`', StringComparison.Ordinal) is var arity and >= 0 ? name[..arity] : name;
}
