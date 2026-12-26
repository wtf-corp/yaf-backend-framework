using System.Linq.Expressions;

namespace YAF.Persistence.EfCore.Paging;

/// <summary>
/// The members a sorted list can be ordered by, each under the name a client uses in <c>sort=field,-other</c>. The id is always the last
/// key, ascending, so the order is total and a cursor never skips or repeats a row. A map is immutable: <see cref="Add"/> returns a new map,
/// so one map can be kept in a static field of the read model.
/// </summary>
/// <typeparam name="TRow">The type of the rows the list query returns.</typeparam>
public sealed class SortMap<TRow>
{
    private const string IdName = "id";

    private readonly Key _id;
    private readonly IReadOnlyDictionary<string, LambdaExpression> _keys;

    /// <summary>Creates a map that orders by the id only, until members are added.</summary>
    /// <param name="id">The id of a row, unique within the list.</param>
    public SortMap(Expression<Func<TRow, object?>> id)
    {
        ArgumentNullException.ThrowIfNull(id);
        _id = new Key(IdName, Unbox(id), false);
        _keys = new Dictionary<string, LambdaExpression>(StringComparer.Ordinal);
    }

    private SortMap(Key id, IReadOnlyDictionary<string, LambdaExpression> keys)
    {
        _id = id;
        _keys = keys;
    }

    /// <summary>Returns a new map that can also order by <paramref name="key"/> under <paramref name="name"/>.</summary>
    /// <param name="name">The name a client sorts by, for example <c>startsAt</c>. It must not be <c>id</c> or a name already added.</param>
    /// <param name="key">The member to order by. Rows with the same value are ordered by the id.</param>
    /// <returns>The new map; this one is unchanged.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty, <c>id</c> or already in the map.</exception>
    public SortMap<TRow> Add(string name, Expression<Func<TRow, object?>> key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(key);
        if (name == IdName || _keys.ContainsKey(name))
        {
            throw new ArgumentException($"The sort name '{name}' is the id or is already in the map.", nameof(name));
        }

        return new SortMap<TRow>(_id, new Dictionary<string, LambdaExpression>(_keys, StringComparer.Ordinal) { [name] = Unbox(key) });
    }

    // The keys of a sort such as "title,-startsAt", with the id appended. A name outside the map throws ArgumentException: the HTTP layer
    // refuses an unknown sort field with 400 before a query runs (08 §3), so reaching here with one is a bug of the read model.
    internal IReadOnlyList<Key> Resolve(string? sort)
    {
        var keys = new List<Key>();
        foreach (var field in (sort ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var descending = field[0] == '-';
            var name = descending ? field[1..] : field;
            if (!_keys.TryGetValue(name, out var selector))
            {
                throw new ArgumentException($"The sort field '{name}' is not in the sort map of {typeof(TRow).Name}.", nameof(sort));
            }

            keys.Add(new Key(name, selector, descending));
        }

        keys.Add(_id);
        return keys;
    }

    // The key typed as its member: the conversion to object, which the compiler adds for a value type, is removed so that the query
    // orders by the member itself, and a reference type keeps its own type so that a cursor's value reads back as that type.
    private static LambdaExpression Unbox(Expression<Func<TRow, object?>> key) =>
        Expression.Lambda(
            key.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : key.Body,
            key.Parameters);

    // One key of a resolved sort: the client's name, the member and its direction.
    internal sealed record Key(string Name, LambdaExpression Selector, bool Descending);
}
