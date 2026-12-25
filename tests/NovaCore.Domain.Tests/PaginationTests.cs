using System.Globalization;
using NovaCore.Abstractions.Pagination;
using Xunit;

namespace NovaCore.Domain.Tests;

public class PaginationTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(3, 3)]
    public void Page_is_clamped_to_at_least_one(int requested, int expected)
    {
        Assert.Equal(expected, new PaginationRequest(requested).Page);
    }

    [Theory]
    [InlineData(0, PaginationRequest.DefaultPageSize)]
    [InlineData(5000, PaginationRequest.MaxPageSize)]
    [InlineData(25, 25)]
    public void PageSize_is_clamped_into_bounds(int requested, int expected)
    {
        Assert.Equal(expected, new PaginationRequest(1, requested).PageSize);
    }

    // Neither runs the constructor: C# zero-initializes the struct for both.
    [Fact]
    public void A_request_made_without_the_constructor_is_the_first_page_of_the_default_size()
    {
        var expected = new PaginationRequest(1, PaginationRequest.DefaultPageSize);

        foreach (var request in new[] { new PaginationRequest(), default })
        {
            Assert.Equal((1, PaginationRequest.DefaultPageSize, 0), (request.Page, request.PageSize, request.Skip));
            Assert.Equal(expected, request);
            Assert.Equal(expected.GetHashCode(), request.GetHashCode());
        }
    }

    [Theory]
    [InlineData(int.MinValue, int.MinValue, 1, PaginationRequest.DefaultPageSize)]
    [InlineData(int.MaxValue, 1, int.MaxValue, 1)]
    [InlineData(2, int.MaxValue, 2, PaginationRequest.MaxPageSize)]
    public void The_boundary_values_come_back_as_clamped(int page, int pageSize, int expectedPage, int expectedSize)
    {
        var request = new PaginationRequest(page, pageSize);

        Assert.Equal((expectedPage, expectedSize), (request.Page, request.PageSize));
    }

    [Fact]
    public void Skip_is_computed_from_page_and_size()
    {
        Assert.Equal(40, new PaginationRequest(3, 20).Skip);
    }

    [Fact]
    public void PagedList_computes_navigation_metadata()
    {
        var page = new PagedList<int>([1, 2, 3], page: 2, pageSize: 3, totalCount: 10);

        Assert.Equal(4, page.TotalPages);
        Assert.True(page.HasPreviousPage);
        Assert.True(page.HasNextPage);
    }

    [Fact]
    public void PagedList_without_a_page_size_has_no_pages()
    {
        var page = new PagedList<int>([], page: 1, pageSize: 0, totalCount: 10);

        Assert.Equal(0, page.TotalPages);
        Assert.False(page.HasNextPage);
    }

    [Fact]
    public void PagedList_map_preserves_metadata()
    {
        var page = new PagedList<int>([1, 2], page: 1, pageSize: 2, totalCount: 2);

        var mapped = page.Map(x => x.ToString(CultureInfo.InvariantCulture));

        Assert.Equal(["1", "2"], mapped.Items);
        Assert.Equal(page.TotalCount, mapped.TotalCount);
    }
}
