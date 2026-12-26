namespace YAF.Persistence.EfCore.Paging;

/// <summary>
/// A page of a sorted list read by keyset: the opaque cursor of the page before and how many rows to return. A list query clamps the limit
/// to [1, <see cref="PagingOptions.MaxLimit"/>]. The cursor is bound to the sort it was read under: one that was forged or read under
/// another sort makes the query throw <see cref="YAF.Application.Errors.InvalidCursorException"/>.
/// </summary>
/// <param name="After">The <see cref="PagedList{T}.NextCursor"/> of the page before, or <see langword="null"/> for the first page.</param>
/// <param name="Limit">The number of rows to return at most.</param>
public readonly record struct Cursor(string? After, int Limit)
{
    // The cursor a list query runs with (05 §3). Math.Clamp throws when MaxLimit is below 1, so a broken setting fails instead of paging.
    internal Cursor Clamp(PagingOptions options) => this with { Limit = Math.Clamp(Limit, 1, options.MaxLimit) };
}
