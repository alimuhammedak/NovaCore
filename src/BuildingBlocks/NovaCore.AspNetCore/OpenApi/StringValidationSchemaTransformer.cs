using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace NovaCore.AspNetCore.OpenApi;

/// <summary>
/// Puts the string rules of two validation attributes into a property's schema, which the document generator leaves
/// out (DAST S-16, ST202): <see cref="RequiredAttribute"/> without <see cref="RequiredAttribute.AllowEmptyStrings"/>
/// refuses an empty or whitespace-only string (<c>minLength: 1</c> unless a larger one is set, and a pattern that asks
/// for one character that isn't whitespace), and <see cref="EmailAddressAttribute"/> refuses a string that isn't an
/// address (<c>format: email</c>). The attributes are read where the validation reads them, on the property
/// (D-103 (1)). A pattern of the property's own (<see cref="RegularExpressionAttribute"/>) stays and the one for
/// <see cref="RequiredAttribute"/> goes into <c>allOf</c> next to it, since the validation applies both; a format the
/// schema already has stays. Both rules are about a <see cref="string"/>: <see cref="RequiredAttribute"/> accepts every
/// value of another type the JSON writes as a string (a <see cref="Uri"/>, a <see cref="char"/>, an enum).
/// </summary>
internal sealed class StringValidationSchemaTransformer : IOpenApiSchemaTransformer
{
    // string.IsNullOrWhiteSpace is char.IsWhiteSpace; the regex \s of JSON Schema (ECMA-262) covers it except U+0085.
    internal const string NotWhiteSpacePattern = @"[^\s\u0085]";

    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        if (context.JsonPropertyInfo is not { AttributeProvider: { } attributes } property || property.PropertyType != typeof(string)
            || schema.Type is not { } type || !type.HasFlag(JsonSchemaType.String))
            return Task.CompletedTask;

        if (attributes.GetCustomAttributes(typeof(RequiredAttribute), inherit: true) is [RequiredAttribute { AllowEmptyStrings: false }, ..])
        {
            if (schema.MinLength is null or < 1)
                schema.MinLength = 1;
            if (schema.Pattern is null)
                schema.Pattern = NotWhiteSpacePattern;
            else
                (schema.AllOf ??= []).Add(new OpenApiSchema { Pattern = NotWhiteSpacePattern });
        }

        if (attributes.IsDefined(typeof(EmailAddressAttribute), inherit: true))
            schema.Format ??= "email";

        return Task.CompletedTask;
    }
}
