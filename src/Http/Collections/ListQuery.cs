using Microsoft.AspNetCore.Http;

namespace YAF.Http.Collections;

/// <summary>
/// The query of a list endpoint declared with <see cref="ListQueryAttribute"/>, as <c>UseYafHttp</c> accepted it before binding
/// (<c>08</c> §3 Collections). A minimal API handler takes it as a parameter, and so does a controller action once
/// <c>AddYafControllers</c> has run. The read model passes <see cref="After"/>, <see cref="Limit"/> and <see cref="Sort"/> on to its
/// cursor, which clamps the limit.
/// </summary>
/// <example>
/// <code language="csharp">
/// // a minimal API endpoint
/// app.MapGet("/sessions", (ListQuery query, IDispatcher dispatcher, CancellationToken ct) =>
///         dispatcher.QueryAsync(new ListSessionsQuery(query.After, query.Limit, query.Sort), ct))
///     .WithMetadata(new ListQueryAttribute { Sort = ["title", "startsAt"] });
///
/// // a controller action
/// [HttpGet]
/// [ListQuery(Sort = ["title", "startsAt"])]
/// public Task&lt;IActionResult&gt; List(ListQuery query, CancellationToken ct) =>
///     Send(new ListSessionsQuery(query.After, query.Limit, query.Sort), ct);
/// </code>
/// </example>
public sealed class ListQuery
{
    internal ListQuery(string? after, int? limit, IReadOnlyList<(string Field, bool Descending)> sort, IReadOnlyDictionary<string, string> filters)
    {
        After = after;
        Limit = limit;
        Sort = sort;
        Filters = filters;
    }

    /// <summary>Gets the cursor of <c>after</c>, as sent; <see langword="null"/> for the first page.</summary>
    public string? After { get; }

    /// <summary>Gets the number of <c>limit</c>, not clamped; <see langword="null"/> when the query has none.</summary>
    public int? Limit { get; }

    /// <summary>
    /// Gets the fields of <c>sort</c> in their order, each spelled as <see cref="ListQueryAttribute.Sort"/> declares it, and descending when
    /// the query wrote it with a leading <c>-</c>. Empty when the query has no <c>sort</c>.
    /// </summary>
    public IReadOnlyList<(string Field, bool Descending)> Sort { get; }

    /// <summary>
    /// Gets the filters the query holds, by the name <see cref="ListQueryAttribute.Filters"/> declares, each with its one value as sent. A
    /// query that gives a filter more than once is refused with <see cref="HttpErrors.MalformedRequest"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> Filters { get; }

    /// <summary>Binds the query that <c>UseYafHttp</c> accepted for the current endpoint; used by minimal APIs and controllers.</summary>
    /// <param name="context">The request's context.</param>
    /// <returns>The accepted query.</returns>
    /// <exception cref="InvalidOperationException">The endpoint does not carry <see cref="ListQueryAttribute"/>, or <c>UseYafHttp</c> did
    /// not run.</exception>
    public static ValueTask<ListQuery?> BindAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ValueTask.FromResult<ListQuery?>(context.Features.Get<ListQuery>() ?? throw new InvalidOperationException(
            "ListQuery binds only on an endpoint declared with [ListQuery], after UseYafHttp."));
    }
}
