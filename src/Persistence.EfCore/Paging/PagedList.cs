namespace YAF.Persistence.EfCore.Paging;

/// <summary>One page of a list, with what a client needs to ask for the next one.</summary>
/// <typeparam name="T">The type of the items.</typeparam>
/// <param name="Items">The items of the page, in the list's total ordering.</param>
/// <param name="HasMore">Whether the list holds items after this page.</param>
/// <param name="NextCursor">The opaque cursor of the next page, or <see langword="null"/> for offset paging and on the last page.</param>
/// <param name="TotalCount">The number of items in the whole list, or <see langword="null"/> when it was not asked for.</param>
public sealed record PagedList<T>(IReadOnlyList<T> Items, bool HasMore, string? NextCursor, long? TotalCount);
