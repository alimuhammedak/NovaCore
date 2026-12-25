using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.JsonPatch.SystemTextJson;
using Xunit;
using AnyPatchDocument = Microsoft.AspNetCore.JsonPatch.SystemTextJson.JsonPatchDocument;

namespace NovaCore.Api.Tests.Integration;

/// <summary>
/// The OpenAPI document of a consumer whose endpoints the Api host doesn't have: the schema transformers' and the schema
/// names' edge cases (<see cref="OpenApiTests"/> has the Api host's own document).
/// </summary>
public sealed class OpenApiSchemaTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // A route constraint makes the schema a plain integer (no string form), and the binder's range holds for it too. A
    // [Range] narrows the type's range and never widens it.
    [Theory]
    [InlineData("constrained", "-2147483648", "2147483647")]
    [InlineData("constrainedLong", "-9223372036854775808", "9223372036854775807")]
    [InlineData("positive", "1", "2147483647")]
    [InlineData("wide", "0", "255")]
    [InlineData("narrow", "10", "20")]
    [InlineData("overlapping", "-5", "127")]
    [InlineData("edge", "9223372036854775806", "9223372036854775807")]
    public async Task An_integer_parameter_shows_the_range_the_binder_and_the_validation_both_accept(
        string name, string minimum, string maximum)
    {
        await using var host = await CoreWebTestHost.StartAsync(app => app.MapGet(
            "/numbers/{constrained:int}/{constrainedLong:long}/{positive:int:min(1)}",
            (int constrained, long constrainedLong, int positive, [Range(-1000, 1000)] byte wide, [Range(10, 20)] byte narrow,
                [Range(-5, 1000)] sbyte? overlapping,
                [Range(typeof(long), "9223372036854775806", "9223372036854775807")] long edge) =>
                TypedResults.Ok(constrained + constrainedLong + positive + wide + narrow + overlapping + edge)));
        using var document = await DocumentAsync(host);

        var schema = document.RootElement.GetProperty("paths").EnumerateObject().Single().Value.GetProperty("get")
            .GetProperty("parameters").EnumerateArray()
            .Single(parameter => string.Equals(parameter.GetProperty("name").GetString(), name, StringComparison.Ordinal))
            .GetProperty("schema");

        Assert.Equal(minimum, schema.GetProperty("minimum").GetRawText());
        Assert.Equal(maximum, schema.GetProperty("maximum").GetRawText());
    }

    // An exclusive limit past the type's range gives way to the type's; one inside it stays.
    [Fact]
    public async Task An_exclusive_range_wider_than_the_type_gives_way_to_the_types_limit()
    {
        await using var host = await CoreWebTestHost.StartAsync(app => app.MapGet("/numbers",
            ([Range(-1000, 100, MinimumIsExclusive = true, MaximumIsExclusive = true)] byte value) => TypedResults.Ok(value)));
        using var document = await DocumentAsync(host);

        var schema = document.RootElement.GetProperty("paths").GetProperty("/numbers").GetProperty("get")
            .GetProperty("parameters")[0].GetProperty("schema");

        Assert.Equal("0", schema.GetProperty("minimum").GetRawText());
        Assert.False(schema.TryGetProperty("exclusiveMinimum", out _));
        Assert.Equal("100", schema.GetProperty("exclusiveMaximum").GetRawText());
    }

    // A component key may hold letters, digits, '.', '-' and '_' only (OpenAPI 3.1, Components Object).
    [Fact]
    public async Task A_type_nested_in_a_generic_type_gets_a_valid_schema_name()
    {
        await using var host = await CoreWebTestHost.StartAsync(app =>
        {
            app.MapPost("/numbers", (Envelope<int>.Request request) => TypedResults.Ok(request.Content));
            app.MapPost("/texts", (Envelope<string>.Request request) => TypedResults.Ok(request.Content));
        });
        using var document = await DocumentAsync(host);

        var names = document.RootElement.GetProperty("components").GetProperty("schemas").EnumerateObject()
            .Select(schema => schema.Name).ToList();

        Assert.All(names, name => Assert.Matches(new Regex("^[a-zA-Z0-9._-]+$", RegexOptions.None, TimeSpan.FromSeconds(1)), name));
        Assert.NotEqual(RequestReference(document, "/numbers"), RequestReference(document, "/texts"), StringComparer.Ordinal);
    }

    // Two types whose names come out the same: the first the document meets keeps the name, the next one gets a number, and
    // each operation shows its own body.
    [Fact]
    public async Task Types_whose_schema_names_collide_get_schemas_of_their_own()
    {
        await using var host = await CoreWebTestHost.StartAsync(app =>
        {
            app.MapPost("/a", (CreateNoteRequest request) => TypedResults.Ok(request.TopLevel));
            app.MapPost("/b", (CreateNote.Request request) => TypedResults.Ok(request.Nested));
            app.MapPost("/c", (Note.LineItem request) => TypedResults.Ok(request.Outer));
            app.MapPost("/d", (NoteLine.Item request) => TypedResults.Ok(request.Inner));
            app.MapPost("/e", (CreateNote.Request request) => TypedResults.Ok(request.Nested));
        });

        using var document = await DocumentAsync(host);
        using var again = await DocumentAsync(host);

        Assert.Equal(document.RootElement.GetRawText(), again.RootElement.GetRawText());
        Assert.Equal(("CreateNoteRequest", "topLevel"), RequestSchema(document, "/a"));
        Assert.Equal(("CreateNoteRequest2", "nested"), RequestSchema(document, "/b"));
        Assert.Equal(("NoteLineItem", "outer"), RequestSchema(document, "/c"));
        Assert.Equal(("NoteLineItem2", "inner"), RequestSchema(document, "/d"));
        Assert.Equal(("CreateNoteRequest2", "nested"), RequestSchema(document, "/e"));
    }

    // The framework gives every JSON Patch document type one name on purpose: a patch looks the same whatever it changes. It
    // knows them by their namespace and name, so the stand-ins below take the place of the package's types.
    [Fact]
    public async Task JSON_Patch_documents_share_one_schema()
    {
        await using var host = await CoreWebTestHost.StartAsync(app =>
        {
            app.MapPost("/a", (JsonPatchDocument<CreateNoteRequest> request) => TypedResults.Ok(request.Operations));
            app.MapPost("/b", (JsonPatchDocument<Labelled> request) => TypedResults.Ok(request.Operations));
            app.MapPost("/c", (AnyPatchDocument request) => TypedResults.Ok(request.Operations));
            app.MapPost("/d", (NotePatch request) => TypedResults.Ok(request.Operations));
            app.MapPost("/own", (JsonPatchDocument request) => TypedResults.Ok(request.Own));
        });
        using var document = await DocumentAsync(host);

        Assert.All(["/a", "/b", "/c", "/d"], path => Assert.Equal("JsonPatchDocument", RequestReference(document, path)));
        Assert.Equal(("JsonPatchDocument2", "own"), RequestSchema(document, "/own"));
    }

    // One type under one name, nullable or not.
    [Fact]
    public async Task A_nullable_value_type_shares_the_schema_of_its_type()
    {
        await using var host = await CoreWebTestHost.StartAsync(app =>
            app.MapPost("/a", (Colors request) => TypedResults.Ok(request.Main)));
        using var document = await DocumentAsync(host);

        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        Assert.True(schemas.TryGetProperty(nameof(Color), out _));
        Assert.False(schemas.TryGetProperty(nameof(Color) + "2", out _));
    }

    // [Required] refuses a string of whitespace only whatever the property's own pattern allows, so the schema states both.
    [Theory]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("1 2", false)]
    [InlineData("a b", true)]
    public async Task A_required_string_with_a_pattern_of_its_own_shows_both_rules(string value, bool accepted)
    {
        await using var host = await CoreWebTestHost.StartAsync(app =>
            app.MapPost("/a", (Labelled request) => TypedResults.Ok(request.Text)));
        using var document = await DocumentAsync(host);

        var text = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(nameof(Labelled))
            .GetProperty("properties").GetProperty("text");
        IEnumerable<JsonElement> schemas = text.TryGetProperty("allOf", out var all) ? [text, .. all.EnumerateArray()] : [text];
        var patterns = schemas.Where(schema => schema.TryGetProperty("pattern", out _))
            .Select(schema => schema.GetProperty("pattern").GetString()!).ToList();

        Assert.Contains("^[a-z ]*$", patterns, StringComparer.Ordinal);
        Assert.Equal(accepted, patterns.TrueForAll(pattern =>
            Regex.IsMatch(value, pattern, RegexOptions.ECMAScript, TimeSpan.FromSeconds(1))));
        var labelled = new Labelled(value);
        Assert.Equal(accepted, Validator.TryValidateObject(
            labelled, new ValidationContext(labelled), validationResults: null, validateAllProperties: true));
    }

    // [Required] refuses a blank string only: it accepts every value of another type the JSON writes as a string.
    [Fact]
    public async Task A_required_value_that_is_not_a_string_gets_no_string_rules()
    {
        await using var host = await CoreWebTestHost.StartAsync(app =>
            app.MapPost("/a", (Separated request) => TypedResults.Ok(request.Separator)));
        using var document = await DocumentAsync(host);

        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        var properties = schemas.GetProperty(nameof(Separated)).GetProperty("properties");

        Assert.All([properties.GetProperty("separator"), properties.GetProperty("link"), schemas.GetProperty(nameof(Color))],
            schema => Assert.False(schema.TryGetProperty("pattern", out _), schema.GetRawText()));
        var separated = new Separated(' ', new Uri("", UriKind.Relative), Color.Red);
        Assert.True(Validator.TryValidateObject(
            separated, new ValidationContext(separated), validationResults: null, validateAllProperties: true));
    }

    private static async Task<JsonDocument> DocumentAsync(CoreWebTestHost host)
    {
        using var client = host.CreateClient();
        return JsonDocument.Parse(await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative), Cancellation));
    }

    private static string RequestReference(JsonDocument document, string path) =>
        document.RootElement.GetProperty("paths").GetProperty(path).GetProperty("post").GetProperty("requestBody")
            .GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!
            ["#/components/schemas/".Length..];

    private static (string Name, string Property) RequestSchema(JsonDocument document, string path)
    {
        var name = RequestReference(document, path);
        var property = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(name)
            .GetProperty("properties").EnumerateObject().Single().Name;
        return (name, property);
    }
}

public static class Envelope<T>
{
    public sealed record Request(T Content);
}

public sealed record CreateNoteRequest(string TopLevel);

public static class CreateNote
{
    public sealed record Request(string Nested);
}

/// <summary>A product's own type, which only shares the name.</summary>
public sealed record JsonPatchDocument(string Own);

public sealed record NotePatch(IReadOnlyList<string> Operations) : JsonPatchDocument<CreateNoteRequest>(Operations);

public static class Note
{
    public sealed record LineItem(string Outer);
}

public static class NoteLine
{
    public sealed record Item(string Inner);
}

[JsonConverter(typeof(JsonStringEnumConverter<Color>))]
public enum Color
{
    Red,
    Green
}

public sealed record Colors(Color Main, Color? Second);

public sealed record Labelled([property: Required, RegularExpression("^[a-z ]*$")] string Text);

public sealed record Separated(
    [property: Required] char Separator, [property: Required] Uri Link, [property: Required] Color Color);
