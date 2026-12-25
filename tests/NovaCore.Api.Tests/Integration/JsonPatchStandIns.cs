// The namespace and the names of Microsoft.AspNetCore.JsonPatch.SystemTextJson's types, by which the framework recognizes
// a JSON Patch document (OpenApiSchemaTests).
namespace Microsoft.AspNetCore.JsonPatch.SystemTextJson;

public sealed record JsonPatchDocument(IReadOnlyList<string> Operations);

public record JsonPatchDocument<TModel>(IReadOnlyList<string> Operations)
    where TModel : class;
