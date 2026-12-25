using System.Runtime.InteropServices;

namespace NovaCore.Abstractions.Pagination;

/// <summary>
/// A normalized paging request. Clamps page/size into sane bounds so a hostile or careless
/// caller cannot ask for page 0 or 100 000 rows. <c>new PaginationRequest()</c> and <c>default</c> are the first page of
/// <see cref="DefaultPageSize"/> rows.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct PaginationRequest
{
    // Kept as distances from the defaults: new() and default skip the constructor and leave every field zero.
    private readonly int _pagesPastFirst;
    private readonly int _sizePastDefault;

    /// <summary>The page size used when none (or a value below 1) is requested.</summary>
    public const int DefaultPageSize = 20;

    /// <summary>The largest page size a caller can get; bigger requests are clamped to this.</summary>
    public const int MaxPageSize = 100;

    /// <summary>Creates a request, clamping out-of-range values instead of rejecting them.</summary>
    /// <param name="page">The 1-based page number; values below 1 become 1.</param>
    /// <param name="pageSize">The page size; values below 1 become <see cref="DefaultPageSize"/>, values above
    /// <see cref="MaxPageSize"/> become <see cref="MaxPageSize"/>.</param>
    public PaginationRequest(int page = 1, int pageSize = DefaultPageSize)
    {
        _pagesPastFirst = page < 1 ? 0 : page - 1;
        _sizePastDefault = pageSize switch
        {
            < 1 => 0,
            > MaxPageSize => MaxPageSize - DefaultPageSize,
            _ => pageSize - DefaultPageSize
        };
    }

    /// <summary>The 1-based page number, as clamped by the constructor.</summary>
    public int Page => _pagesPastFirst + 1;

    /// <summary>The page size, as clamped by the constructor.</summary>
    public int PageSize => _sizePastDefault + DefaultPageSize;

    /// <summary>
    /// Number of rows to skip for the current page. A page past <see cref="int.MaxValue"/> rows skips
    /// <see cref="int.MaxValue"/> (an empty page) instead of overflowing.
    /// </summary>
    public int Skip => (int)Math.Min((Page - 1L) * PageSize, int.MaxValue);
}
