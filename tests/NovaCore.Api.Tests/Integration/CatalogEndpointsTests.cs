using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.Modules.Catalog.Authorization;
using NovaCore.Modules.Catalog.Domain;
using NovaCore.Modules.Catalog.Infrastructure;
using Xunit;

namespace NovaCore.Api.Tests.Integration;

/// <summary>
/// PLAN F5.3 (moved to 4b, D-033): the Catalog endpoints with valid bodies, end to end. <see cref="ValidationTests"/> pins
/// the rejected bodies; these show that valid ones are accepted and do what they say. Paying for a product runs end to end
/// in <see cref="StockReservationTests"/>.
/// </summary>
public sealed class CatalogEndpointsTests(NovaCoreApiFactory factory) : IClassFixture<NovaCoreApiFactory>
{
    [Fact]
    public async Task A_created_product_can_be_read_and_is_listed()
    {
        using var client = CatalogClient();
        var name = UniqueName();

        var created = await client.PostAsJsonAsync("/api/v1/products",
            new { name, description = "A test widget", price = 9.99m, stock = 5 });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/products/{id}", created.Headers.Location?.OriginalString);

        var product = await client.GetFromJsonAsync<ProductBody>(created.Headers.Location);
        Assert.Equal(new ProductBody(id, name, "A test widget", 9.99m, 5, IsActive: true), product);

        var page = await client.GetFromJsonAsync<ProductPage>($"/api/v1/products?search={name}");
        Assert.Equal([id], page!.Items.Select(item => item.Id));
        Assert.Equal(1, page.TotalCount);
    }

    // The names differ only where a wildcard would match: % and _ are LIKE's, [ is SQL Server's, \ is the escape itself.
    [Theory]
    [InlineData("50%", "500")]
    [InlineData("a_b", "axb")]
    [InlineData("[ab]", "a")]
    [InlineData(@"a\b", "ab")]
    public async Task A_search_takes_its_text_literally(string text, string lookalike)
    {
        using var client = CatalogClient();
        var prefix = UniqueName();
        var match = await factory.AddProductAsync(stock: 1, name: prefix + text);
        await factory.AddProductAsync(stock: 1, name: prefix + lookalike);

        var page = await client.GetFromJsonAsync<ProductPage>($"/api/v1/products?search={Uri.EscapeDataString(prefix + text)}");

        Assert.Equal([match], page!.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task Products_with_the_same_name_keep_one_order_across_pages()
    {
        using var client = CatalogClient();
        var name = UniqueName();
        var products = Enumerable.Range(0, 3).Select(_ => new Product(name, null, 10m, 1)).OrderBy(product => product.Id).ToList();

        // Saved against the order of their ids, one at a time: without a second key the rows come back as they were stored.
        foreach (var product in Enumerable.Reverse(products))
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            catalog.Products.Add(product);
            await catalog.SaveChangesAsync();
        }

        var listed = new List<Guid>();
        for (var number = 1; number <= products.Count; number++)
        {
            var page = await client.GetFromJsonAsync<ProductPage>($"/api/v1/products?search={name}&pageSize=1&page={number}");
            listed.AddRange(page!.Items.Select(item => item.Id));
        }

        Assert.Equal(products.Select(product => product.Id), listed);
    }

    [Fact]
    public async Task An_updated_product_reads_back_with_its_new_values()
    {
        using var client = CatalogClient();
        var id = await CreateProductAsync(client);
        var name = UniqueName();

        var updated = await client.PutAsJsonAsync($"/api/v1/products/{id}",
            new { name, description = (string?)null, price = 12.50m, stock = 8 });

        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        var product = await client.GetFromJsonAsync<ProductBody>($"/api/v1/products/{id}");
        Assert.Equal(new ProductBody(id, name, null, 12.50m, 8, IsActive: true), product);
    }

    [Fact]
    public async Task A_deleted_product_is_gone()
    {
        using var client = CatalogClient();
        var id = await CreateProductAsync(client);

        var deleted = await client.DeleteAsync(new Uri($"/api/v1/products/{id}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var read = await client.GetAsync(new Uri($"/api/v1/products/{id}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        var problem = await read.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("product.not_found", problem.GetProperty("code").GetString());
    }

    // S-12, D-102 (8): includeInactive shows inactive products only to a caller who may update them.
    [Fact]
    public async Task A_reader_who_cannot_update_products_does_not_see_inactive_ones()
    {
        var name = UniqueName();
        await factory.AddProductAsync(stock: 5, active: false, name: name);
        using var client = factory.CreateClientWithPermissions(CatalogPermissions.ProductsRead);

        var page = await client.GetFromJsonAsync<ProductPage>($"/api/v1/products?includeInactive=true&search={name}");

        Assert.Empty(page!.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [Fact]
    public async Task A_caller_who_can_update_products_sees_inactive_ones()
    {
        var name = UniqueName();
        var id = await factory.AddProductAsync(stock: 5, active: false, name: name);
        using var client = factory.CreateClientWithPermissions(
            CatalogPermissions.ProductsRead, CatalogPermissions.ProductsUpdate);

        var page = await client.GetFromJsonAsync<ProductPage>($"/api/v1/products?includeInactive=true&search={name}");

        Assert.Equal([id], page!.Items.Select(item => item.Id));
        Assert.False(page.Items[0].IsActive);
        Assert.Equal(1, page.TotalCount);
    }

    private HttpClient CatalogClient() => factory.CreateClientWithPermissions(
        CatalogPermissions.ProductsCreate, CatalogPermissions.ProductsRead,
        CatalogPermissions.ProductsUpdate, CatalogPermissions.ProductsDelete);

    private static async Task<Guid> CreateProductAsync(HttpClient client)
    {
        var created = await client.PostAsJsonAsync("/api/v1/products",
            new { name = UniqueName(), price = 10m, stock = 3 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    // The tests share one database: a unique name finds this test's product in the list.
    private static string UniqueName() => $"Widget {Guid.NewGuid():N}";

    private sealed record ProductBody(Guid Id, string Name, string? Description, decimal Price, int Stock, bool IsActive);

    private sealed record ProductPage(IReadOnlyList<ProductBody> Items, long TotalCount);
}
