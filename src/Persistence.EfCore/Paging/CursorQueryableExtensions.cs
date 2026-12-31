using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Paging;

/// <summary>Reads a sorted list page by page with a <see cref="Cursor"/> (05 §3).</summary>
public static class CursorQueryableExtensions
{
    /// <summary>
    /// Returns the page of <paramref name="query"/> that follows <see cref="Cursor.After"/> in the order of <paramref name="sort"/>, in one
    /// statement with a keyset predicate instead of an offset. The order is total: the id is the last key, and a null sort value comes after
    /// every value in either direction.
    /// </summary>
    /// <typeparam name="TRow">The type of the rows.</typeparam>
    /// <param name="query">The rows of the list, filtered but not ordered.</param>
    /// <param name="map">The members the list can be ordered by.</param>
    /// <param name="sort">The sort, such as <c>title,-startsAt</c>, or <see langword="null"/> or empty for the id only.</param>
    /// <param name="cursor">The cursor. Its limit is clamped to [1, <see cref="PagingOptions.MaxLimit"/>].</param>
    /// <param name="paging">The application's paging options.</param>
    /// <param name="ct">Cancels the query.</param>
    /// <returns>
    /// The rows of the page, whether more follow, and the cursor of the next page, which is <see langword="null"/> on the last page. The
    /// total count is not read.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/>, <paramref name="map"/> or <paramref name="paging"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sort"/> names a field that is not in <paramref name="map"/>.</exception>
    /// <exception cref="YAF.Application.Errors.InvalidCursorException">
    /// <see cref="Cursor.After"/> was forged or read under another sort.
    /// </exception>
    public static async Task<PagedList<TRow>> ToCursorListAsync<TRow>(
        this IQueryable<TRow> query, SortMap<TRow> map, string? sort, Cursor cursor, PagingOptions paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(paging);
        var keys = map.Resolve(sort);
        var limit = cursor.Clamp(paging).Limit;
        if (cursor.After is { } after)
        {
            query = query.Where(After(keys, CursorToken.Read(keys, after)));
        }

        // One row past the page tells whether more follow. At int.MaxValue there is no such row to ask for: a list cannot hold that many.
        var fetch = limit == int.MaxValue ? limit : limit + 1;
        var rows = await Order(query, keys).Take(fetch).ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count <= limit)
        {
            return new PagedList<TRow>(rows, false, null, null);
        }

        rows.RemoveAt(limit);
        var last = rows[^1];
        return new PagedList<TRow>(rows, true, CursorToken.Write(keys, [.. keys.Select(key => key.Selector.Compile().DynamicInvoke(last))]), null);
    }

    // ORDER BY each key, a nullable one after "key IS NULL" so that its nulls come last in both directions.
    private static IQueryable<TRow> Order<TRow>(IQueryable<TRow> query, IReadOnlyList<SortMap<TRow>.Key> keys)
    {
        var ordered = query;
        var first = true;
        foreach (var key in keys)
        {
            if (CanBeNull(key.Selector.ReturnType))
            {
                var parameter = key.Selector.Parameters[0];
                ordered = By(ordered, Expression.Lambda(IsNull(key.Selector.Body), parameter), false, first);
                first = false;
            }

            ordered = By(ordered, key.Selector, key.Descending, first);
            first = false;
        }

        return ordered;
    }

    private static IQueryable<TRow> By<TRow>(IQueryable<TRow> query, LambdaExpression key, bool descending, bool first)
    {
        var method = first
            ? descending ? nameof(Queryable.OrderByDescending) : nameof(Queryable.OrderBy)
            : descending ? nameof(Queryable.ThenByDescending) : nameof(Queryable.ThenBy);
        var call = Expression.Call(typeof(Queryable), method, [typeof(TRow), key.ReturnType], query.Expression, Expression.Quote(key));
        return query.Provider.CreateQuery<TRow>(call);
    }

    // The rows after the cursor's values: (k1 after v1) or (k1 = v1 and k2 after v2) or … A value is a parameter of the statement.
    private static Expression<Func<TRow, bool>> After<TRow>(IReadOnlyList<SortMap<TRow>.Key> keys, object?[] values)
    {
        var row = Expression.Parameter(typeof(TRow), "row");
        Expression? predicate = null;
        Expression equal = Expression.Constant(true);
        for (var i = 0; i < keys.Count; i++)
        {
            var member = new Rebind(keys[i].Selector.Parameters[0], row).Visit(keys[i].Selector.Body);
            var value = Parameter(member.Type, values[i]);
            if (values[i] is not null)
            {
                var after = Expression.AndAlso(equal, Later(member, value, keys[i].Descending));
                predicate = predicate is null ? after : Expression.OrElse(predicate, after);
            }

            equal = Expression.AndAlso(equal, values[i] is null ? IsNull(member) : Expression.Equal(member, value));
        }

        return Expression.Lambda<Func<TRow, bool>>(predicate ?? Expression.Constant(false), row);
    }

    // A member strictly after its value, which is not null. Nulls come last, so every null follows a value and nothing follows a null.
    private static Expression Later(Expression member, Expression value, bool descending)
    {
        var type = Nullable.GetUnderlyingType(member.Type) ?? member.Type;
        var left = member.Type == type ? member : Expression.Property(member, nameof(Nullable<int>.Value));
        var right = value.Type == type ? value : Expression.Property(value, nameof(Nullable<int>.Value));
        Expression comparison;
        if (type.IsPrimitive || type == typeof(decimal) || type.GetMethod("op_GreaterThan", [type, type]) is not null)
        {
            comparison = descending ? Expression.LessThan(left, right) : Expression.GreaterThan(left, right);
        }
        else
        {
            var compareTo = type.GetMethod(nameof(IComparable<int>.CompareTo), [type])
                ?? throw new NotSupportedException($"A sort key of type {type.Name} cannot be compared with a cursor's value.");
            var compared = Expression.Call(left, compareTo, right);
            var zero = Expression.Constant(0);
            comparison = descending ? Expression.LessThan(compared, zero) : Expression.GreaterThan(compared, zero);
        }

        return CanBeNull(member.Type) ? Expression.OrElse(IsNull(member), comparison) : comparison;
    }

    // The value as a captured variable, which EF Core sends as a parameter rather than writing it into the statement.
    private static MemberExpression Parameter(Type type, object? value)
    {
        var box = Activator.CreateInstance(typeof(StrongBox<>).MakeGenericType(type), value)!;
        return Expression.Field(Expression.Constant(box), nameof(StrongBox<int>.Value));
    }

    private static bool CanBeNull(Type type) => !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;

    private static BinaryExpression IsNull(Expression member) => Expression.Equal(member, Expression.Constant(null, member.Type));

    // Puts a key's member on the predicate's one parameter.
    private sealed class Rebind(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
