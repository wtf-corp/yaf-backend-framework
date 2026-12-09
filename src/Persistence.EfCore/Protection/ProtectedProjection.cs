using System.Collections.ObjectModel;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Microsoft.EntityFrameworkCore;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Tenancy;

namespace YAF.Persistence.EfCore.Protection;

// 05 §3, §6 (Read models); plan 0023, T30. The final Select of a read-model query, taken apart so that its protected members are filled
// with clear values. Each value the row is built from is a slot; a slot that fills a [Protected] member of the row type must read the
// stored text of a protected member of a [MementoData] class (x.EmailProtected), and the query then also reads that object's id and tenant
// id. The query runs with the slots as an array, the stored texts of all rows are unprotected in one batch, and the row is built from the
// array. Anything else is refused naming the member (fail closed): neither ciphertext nor a guess is put in a protected member. The Select
// is analysed for every row type, also one with no [Protected] member, so that no member is filled with stored text (plan 0024, T11). The
// object of a shared class that declares protected data has no tenant id: the query reads none for it, and it is unprotected with the empty
// one (05 §6; plan 0024, T30). A body that is a stored text, and a slot that constructs a value from one at any depth, are refused (plan 0026,
// T5).
internal sealed class ProtectedProjection<T>
{
    private const string StoredSuffix = "Protected";

    private readonly Func<object?[], T> _create;
    private readonly List<Field> _fields;

    private ProtectedProjection(IQueryable<object?[]> slots, Func<object?[], T> create, List<Field> fields)
        => (Slots, _create, _fields) = (slots, create, fields);

    // The query of the slots, each row an array: the values the row is built from, then the id and tenant id of each protected one's object
    // (the id alone for a shared class that declares protected data).
    public IQueryable<object?[]> Slots { get; }

    // The projection of the query; null when the row type has no [Protected] member and no member is filled from a stored text, and the query
    // runs as it is.
    public static ProtectedProjection<T>? Of(IQueryable<T> query)
    {
        List<PropertyInfo> marked = [.. typeof(T).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(property => property.IsDefined(typeof(ProtectedAttribute), inherit: true))];
        if (query.Expression is not MethodCallExpression { Method.Name: nameof(Queryable.Select) } select
            || select.Method.DeclaringType != typeof(Queryable)
            || select.Arguments is not [var source, UnaryExpression { Operand: LambdaExpression { Parameters: [var parameter] } selector }])
        {
            return marked.Count == 0 ? null : throw Unresolvable(marked[0], "the query does not end with a Select that constructs the row");
        }

        // A body that is a stored text, also through a conversion, would return it as the row (plan 0026, T5).
        if (StoredText(Unconverted(selector.Body)) is var (whole, wholeProperty, _))
        {
            throw new NotSupportedException(
                $"The Select returns the stored text {whole.Type.Name}.{wholeProperty.Name} as the whole row. A stored text is never returned: "
                + "construct a row with a [Protected] member filled from it.");
        }

        if (selector.Body is not (NewExpression or MemberInitExpression))
        {
            return marked.Count == 0 ? null : throw Unresolvable(marked[0], "the query does not end with a Select that constructs the row");
        }

        var (construction, bindings) = selector.Body is MemberInitExpression init
            ? (init.NewExpression, init.Bindings)
            : ((NewExpression)selector.Body, ReadOnlyCollection<MemberBinding>.Empty);
        var parameters = construction.Constructor?.GetParameters() ?? [];
        var slots = construction.Arguments
            .Select((argument, index) => (Value: argument, Member: construction.Members?[index].Name ?? parameters[index].Name))
            .ToList();
        foreach (var binding in bindings)
        {
            slots.Add(binding is MemberAssignment assignment
                ? (assignment.Expression, assignment.Member.Name)
                : throw Unresolvable(typeof(T), binding.Member.Name, "its initializer is not an assignment"));
        }

        var fields = new List<Field>();
        var extra = new List<Expression>();
        for (var slot = 0; slot < slots.Count; slot++)
        {
            var (value, name) = slots[slot];
            var stored = StoredText(value);
            if (marked.Find(property => Fills(name, property)) is not { } member)
            {
                if (stored is not null)
                {
                    throw Unresolvable(typeof(T), name, "it reads the stored text of a protected member but is not marked [Protected]");
                }

                // A construction in the slot, at any depth, would carry a stored text in a member nobody unprotects (plan 0026, T5).
                if (NestedStoredText(value) is var (nestedData, nestedProperty))
                {
                    throw Unresolvable(typeof(T), name, $"it constructs a value from the stored text {nestedData.Name}.{nestedProperty.Name}");
                }

                continue;
            }

            var (data, property, field) = stored
                ?? throw Unresolvable(member, "it does not read the stored text of a protected member of a [MementoData] class");
            if (data.Type.GetProperty(property.Name[..^StoredSuffix.Length], BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.PropertyType == typeof(byte[]))
            {
                throw Unresolvable(member, "it reads a protected byte[] member, whose clear value is no text");
            }

            var shared = data.Type.GetCustomAttribute<SharedAcrossTenantsAttribute>() is { ProtectedData: true };
            fields.Add(new Field(slot, slots.Count + extra.Count, shared, data.Type, property, field));
            extra.Add(Expression.Property(data, nameof(AggregateData.Id)));
            if (!shared)
            {
                extra.Add(Expression.Call(typeof(EF), nameof(EF.Property), [typeof(Guid)], data, Expression.Constant(TenantFilters.TenantId)));
            }
        }

        if (marked.Find(property => fields.Count(field => Fills(slots[field.Slot].Member, property)) != 1) is { } unfilled)
        {
            throw Unresolvable(unfilled, "it is not filled exactly once, by a constructor argument of the same name or an initializer");
        }

        if (fields.Count == 0)
        {
            return null;
        }

        var array = Expression.NewArrayInit(
            typeof(object), slots.Select(slot => slot.Value).Concat(extra).Select(value => Expression.Convert(value, typeof(object))));
        var lambda = Expression.Quote(Expression.Lambda(array, parameter));
        var call = Expression.Call(typeof(Queryable), nameof(Queryable.Select), [parameter.Type, typeof(object[])], source, lambda);
        return new ProtectedProjection<T>(query.Provider.CreateQuery<object?[]>(call), Factory(construction, bindings, slots), fields);
    }

    // The rows built from the slots of each, with the clear value of each protected member; the stored texts of all rows are unprotected in
    // one batch.
    public async Task<List<T>> RowsAsync(IReadOnlyList<object?[]> slots, IFieldProtector protector, CancellationToken ct)
    {
        var batch = new List<(object?[] Slots, Field Field, IProtectedData Data)>();
        foreach (var row in slots)
        {
            foreach (var field in _fields)
            {
                var data = (IProtectedData)Activator.CreateInstance(field.DataType)!;
                field.Stored.SetValue(data, row[field.Slot]);
                field.DataType.GetProperty(nameof(AggregateData.Id))!.SetValue(data, row[field.Ids]);
                batch.Add((row, field, data));
            }
        }

        if (batch.Count > 0)
        {
            ProtectedRow[] rows = [.. batch.Select(item => new ProtectedRow(
                item.Data, TenantId.From(item.Field.Shared ? Guid.Empty : (Guid)item.Slots[item.Field.Ids + 1]!)))];
            await protector.UnprotectAsync(rows, ct).ConfigureAwait(false);
        }

        foreach (var (row, field, data) in batch)
        {
            row[field.Slot] = data.GetClear(field.Index) is { } clear ? Encoding.UTF8.GetString(clear) : null;
        }

        return [.. slots.Select(_create)];
    }

    // A constructor argument fills the member of the same name, in any case; an initializer the member it assigns.
    private static bool Fills(string? slot, PropertyInfo member) => string.Equals(slot, member.Name, StringComparison.OrdinalIgnoreCase);

    // Builds the row from the slots: the original construction with each value read from its place in the array.
    private static Func<object?[], T> Factory(
        NewExpression construction, ReadOnlyCollection<MemberBinding> bindings, List<(Expression Value, string? Member)> slots)
    {
        var array = Expression.Parameter(typeof(object?[]), "slots");
        Expression Slot(int index) => Expression.Convert(Expression.ArrayIndex(array, Expression.Constant(index)), slots[index].Value.Type);
        var created = construction.Update(construction.Arguments.Select((_, index) => Slot(index)));
        Expression body = bindings.Count == 0
            ? created
            : Expression.MemberInit(
                created, bindings.Select((binding, index) => ((MemberAssignment)binding).Update(Slot(construction.Arguments.Count + index))));
        return Expression.Lambda<Func<object?[], T>>(body, array).Compile();
    }

    // The data object, the stored text property and the field position the value reads, when it is the stored text of a protected member of
    // a [MementoData] class; null otherwise.
    private static (Expression Data, PropertyInfo Property, int Field)? StoredText(Expression value)
    {
        if (value is not MemberExpression { Expression: { } data, Member: PropertyInfo property }
            || !property.Name.EndsWith(StoredSuffix, StringComparison.Ordinal)
            || property.PropertyType != typeof(string)
            || !typeof(IProtectedData).IsAssignableFrom(data.Type)
            || !data.Type.IsDefined(typeof(MementoDataAttribute), inherit: false))
        {
            return null;
        }

        // The generated code sets each field's stored text through its property; the field whose text the property then holds is its own.
        var probe = (IProtectedData)Activator.CreateInstance(data.Type)!;
        for (var field = 0; field < probe.ProtectedFields.Count; field++)
        {
            probe.SetStored(field, StoredSuffix);
            if (ReferenceEquals(property.GetValue(probe), StoredSuffix))
            {
                return (data, property, field);
            }

            probe.SetStored(field, null);
        }

        return null;
    }

    // The data class and stored text property a construction reads among its arguments or assignments, at any depth; null when the value is
    // no construction or reads none. A stored text wrapped in a call or an operator is not seen (UnprotectedQueryableExtensions, remarks).
    private static (Type Data, PropertyInfo Property)? NestedStoredText(Expression value)
    {
        var parts = Unconverted(value) switch
        {
            NewExpression created => created.Arguments.AsEnumerable(),
            MemberInitExpression init => init.Bindings.OfType<MemberAssignment>().Select(assignment => assignment.Expression)
                .Prepend(init.NewExpression),
            _ => Enumerable.Empty<Expression>(),
        };
        foreach (var part in parts)
        {
            if (StoredText(Unconverted(part)) is var (data, property, _))
            {
                return (data.Type, property);
            }

            if (NestedStoredText(part) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    // The value without the conversions around it.
    private static Expression Unconverted(Expression value)
    {
        while (value is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } conversion)
        {
            value = conversion.Operand;
        }

        return value;
    }

    private static NotSupportedException Unresolvable(PropertyInfo member, string reason)
        => Unresolvable(member.DeclaringType ?? typeof(T), member.Name, reason);

    private static NotSupportedException Unresolvable(Type row, string? member, string reason) => new(
        $"The member {row.Name}.{member} of the read model cannot be filled with a clear value: {reason}. A stored text is never returned.");

    // A protected member of the row: the slot it fills, the place of its object's id (the tenant id follows, except for a shared class that
    // declares protected data), and its stored field.
    private sealed record Field(int Slot, int Ids, bool Shared, Type DataType, PropertyInfo Stored, int Index);
}
