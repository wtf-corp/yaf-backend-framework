namespace YAF.Persistence.EfCore.Paging;

/// <summary>
/// A page of a list query: how many rows to skip and how many to return. A list query clamps the limit to
/// [1, <see cref="PagingOptions.MaxLimit"/>] and a negative offset to zero.
/// </summary>
/// <param name="Offset">The number of rows to skip.</param>
/// <param name="Limit">The number of rows to return at most.</param>
public readonly record struct Page(int Offset, int Limit)
{
    // The page a list query runs with (05 §3). Math.Clamp throws when MaxLimit is below 1, so a broken setting fails instead of paging.
    internal Page Clamp(PagingOptions options) => new(Math.Max(0, Offset), Math.Clamp(Limit, 1, options.MaxLimit));
}
