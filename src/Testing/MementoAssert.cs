using System.Collections;
using System.Reflection;
using YAF.Core.Ids;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Testing.Mementos;

namespace YAF.Testing;

/// <summary>
/// Asserts that an entity's hand-written <c>Snapshot</c> and <c>Restore</c> lose nothing: a snapshot, a restore from it and a second
/// snapshot give two mementos that are equal in every member. <see cref="RoundTrips{TData}"/> starts from a data class it fills instead of
/// from an entity. A failed assertion throws <see cref="YafAssertionException"/>, whose message names the path of the first member that
/// differs and never a value.
/// </summary>
/// <example>
/// <code>
/// var booking = Booking.Create(BookingId.New(), "Workshop");
/// booking.AddLine(BookingLineId.New(), 2);
///
/// MementoAssert.RoundTrips(booking, () => new BookingData());
/// </code>
/// </example>
public static class MementoAssert
{
    /// <summary>
    /// Snapshots <paramref name="entity"/> into a memento from <paramref name="mementoFactory"/>, restores a new entity from it with
    /// <c>TEntity.Restore</c>, snapshots that into a second memento, and compares the two.
    /// </summary>
    /// <remarks>
    /// Every property of <typeparamref name="TMemento"/> and of the interfaces it inherits is compared with <see cref="object.Equals(object, object)"/>.
    /// A property of type <see cref="IList{T}"/> whose items are <see cref="IEntityMemento"/> is compared item by item, matched by
    /// <see cref="IEntityMemento.Id"/>, with the same rule; the path of a member of a child reads <c>Lines[&lt;id&gt;].Quantity</c>.
    /// Give the entity a value in every member, so that a member the restore forgets differs from its default.
    /// </remarks>
    /// <typeparam name="TId">The entity's typed id.</typeparam>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <typeparam name="TMemento">The entity's memento interface.</typeparam>
    /// <param name="entity">The entity to round-trip, an aggregate root or a child entity.</param>
    /// <param name="mementoFactory">Creates an empty memento, usually the data class that infrastructure declares for the interface.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entity"/> or <paramref name="mementoFactory"/> is <see langword="null"/>.</exception>
    /// <exception cref="YafAssertionException">A member differs after the round trip; the message names its path.</exception>
    public static void RoundTrips<TId, TEntity, TMemento>(Entity<TId, TEntity, TMemento> entity, Func<TMemento> mementoFactory)
        where TId : struct, ITypedId<TId>
        where TEntity : Entity<TId, TEntity, TMemento>, IOriginator<TEntity, TMemento>
        where TMemento : IEntityMemento
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(mementoFactory);

        var before = mementoFactory();
        entity.Snapshot(before);
        var after = mementoFactory();
        TEntity.Restore(before).Snapshot(after);

        var difference = Compare(typeof(TMemento), before, after, string.Empty);
        if (difference is not null)
        {
            throw new YafAssertionException(
                $"Expected the memento of {typeof(TEntity).Name} to survive Snapshot, Restore and Snapshot unchanged, but {difference}.");
        }
    }

    /// <summary>
    /// Fills a new <typeparamref name="TData"/> with a distinct value in every member the domain owns, restores the entity that declares its
    /// memento interface with <c>TEntity.Restore</c>, snapshots that entity into a second <typeparamref name="TData"/>, and compares the two.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The memento interface is the interface of <typeparamref name="TData"/> that is nested in an entity, its originator. Each member the
    /// domain owns gets a value that is not its type's default and differs from the other members' values: primitives, typed ids, enums,
    /// smart enumerations, the value objects of <c>YAF.Domain.ValueObjects</c> and their nullable forms. Each child collection gets one
    /// child from the memento's factory method, filled the same way. The members persistence fills, the tenant, the stamps and the deletion,
    /// keep their default in both data classes and so are not round-tripped. The two are compared as by the overload that takes an entity.
    /// </para>
    /// <para>
    /// A memento with a member of another type is round-tripped with
    /// <see cref="RoundTrips{TId, TEntity, TMemento}(Entity{TId, TEntity, TMemento}, Func{TMemento})"/>, from an entity with a value in
    /// every member.
    /// </para>
    /// </remarks>
    /// <typeparam name="TData">The data class of an entity's memento interface, usually the one <c>[MementoData]</c> generates.</typeparam>
    /// <exception cref="YafAssertionException">
    /// No interface of <typeparamref name="TData"/> is nested in its entity, a member has a type that is not filled, or a member differs
    /// after the round trip; the message names the data class or the member's path.
    /// </exception>
    /// <example>
    /// <code>
    /// MementoAssert.RoundTrips&lt;BookingData&gt;();
    /// </code>
    /// </example>
    public static void RoundTrips<TData>()
        where TData : class, IEntityMemento, new()
    {
        var entityBase = OriginatorOf(typeof(TData)) ?? throw new YafAssertionException(
            $"Cannot find the entity of {typeof(TData).Name}: none of its interfaces is nested in an entity that it is the memento of. "
            + "Round-trip this memento with MementoAssert.RoundTrips(entity, mementoFactory).");
        var types = entityBase.GetGenericArguments();
        var before = new TData();
        MementoValueFiller.Fill(before, types[2]);
        var after = new TData();
        typeof(MementoAssert).GetMethod(nameof(RestoreAndSnapshot), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(types).CreateDelegate<Action<IEntityMemento, IEntityMemento>>()(before, after);

        var difference = Compare(types[2], before, after, string.Empty);
        if (difference is not null)
        {
            throw new YafAssertionException(
                $"Expected the memento of {types[1].Name}, filled in a {typeof(TData).Name}, to survive Restore and Snapshot unchanged, but {difference}.");
        }
    }

    private static void RestoreAndSnapshot<TId, TEntity, TMemento>(IEntityMemento before, IEntityMemento after)
        where TId : struct, ITypedId<TId>
        where TEntity : Entity<TId, TEntity, TMemento>, IOriginator<TEntity, TMemento>
        where TMemento : IEntityMemento =>
        TEntity.Restore((TMemento)before).Snapshot((TMemento)after);

    // The Entity<TId, TSelf, TMemento> base of the entity in which one of the data class's interfaces is nested as its memento, or null.
    private static Type? OriginatorOf(Type dataType) =>
        dataType.GetInterfaces()
            .Select(contract => (Contract: contract, Entity: EntityBaseOf(contract.DeclaringType)))
            .Where(pair => pair.Entity?.GetGenericArguments() is [_, var self, var memento]
                && self == pair.Contract.DeclaringType && memento == pair.Contract)
            .Select(pair => pair.Entity)
            .FirstOrDefault();

    private static Type? EntityBaseOf(Type? type) =>
        type is null ? null
        : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Entity<,,>) ? type
        : EntityBaseOf(type.BaseType);

    private static string? Compare(Type mementoType, object before, object after, string path)
    {
        foreach (var property in PropertiesOf(mementoType))
        {
            var memberPath = path + property.Name;
            var beforeValue = property.GetValue(before);
            var afterValue = property.GetValue(after);
            var childType = ChildMementoType(property.PropertyType);
            var difference = childType is not null && beforeValue is not null && afterValue is not null
                ? CompareChildren(childType, (IEnumerable)beforeValue, (IEnumerable)afterValue, memberPath)
                : Equals(beforeValue, afterValue) ? null : $"the member '{memberPath}' differs";
            if (difference is not null)
            {
                return difference;
            }
        }

        return null;
    }

    private static string? CompareChildren(Type childType, IEnumerable before, IEnumerable after, string path)
    {
        var restored = after.Cast<IEntityMemento>().ToList();
        foreach (var child in before.Cast<IEntityMemento>())
        {
            var childPath = $"{path}[{child.Id}]";
            var match = restored.Find(candidate => candidate.Id == child.Id);
            var difference = match is null
                ? $"the child '{childPath}' is missing after the round trip"
                : Compare(childType, child, match, childPath + ".");
            if (difference is not null)
            {
                return difference;
            }

            restored.Remove(match!);
        }

        return restored.Count == 0 ? null : $"the child '{path}[{restored[0].Id}]' was added by the round trip";
    }

    // The memento interface's own properties first, then those of the interfaces it inherits, in a stable order.
    private static IEnumerable<PropertyInfo> PropertiesOf(Type mementoType) =>
        new[] { mementoType }
            .Concat(mementoType.GetInterfaces().OrderBy(type => type.FullName, StringComparer.Ordinal))
            .SelectMany(type => type.GetProperties())
            .Where(property => property.CanRead && property.GetIndexParameters().Length == 0);

    private static Type? ChildMementoType(Type propertyType) =>
        propertyType.IsGenericType
        && propertyType.GetGenericTypeDefinition() == typeof(IList<>)
        && typeof(IEntityMemento).IsAssignableFrom(propertyType.GetGenericArguments()[0])
            ? propertyType.GetGenericArguments()[0]
            : null;
}
