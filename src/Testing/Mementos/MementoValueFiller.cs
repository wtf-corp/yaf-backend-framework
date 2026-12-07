using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using YAF.Core.Ids;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;

namespace YAF.Testing.Mementos;

/// <summary>
/// Fills a new memento for a round trip (02 §5): each settable member the domain owns gets a value that is not its type's default and
/// differs from those of the other members, so that a restore that forgets or swaps a member shows. The members persistence fills, the
/// tenant, the stamps and the deletion, keep their default.
/// </summary>
/// <remarks>
/// It fills primitives, typed ids (through <c>TId.From</c>), enums (a defined value other than zero), smart enumerations (an element of
/// <c>All</c>), the value objects of <c>YAF.Domain.ValueObjects</c> and their nullable forms, and gives each child collection one child that
/// the memento's factory method creates, filled the same way. The values are the same on every run.
/// </remarks>
internal sealed class MementoValueFiller
{
    // 2026-01-01T00:00:00Z, where a TestClock starts by default; instants and dates count from it.
    private static readonly DateTimeOffset s_start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // Value number n of each type that is not an enum, a typed id, a smart enumeration or a number.
    private static readonly FrozenDictionary<Type, Func<int, object>> s_values = new Dictionary<Type, Func<int, object>>
    {
        [typeof(string)] = n => SyntheticData.Name(n, "Value"),
        [typeof(Guid)] = n => new TestIds(n).NextGuid(),
        [typeof(DateTimeOffset)] = n => s_start.AddMinutes(n),
        [typeof(DateOnly)] = n => Day(n),
        [typeof(TimeOnly)] = n => TimeOnly.MinValue.AddMinutes(n),
        [typeof(TimeSpan)] = n => TimeSpan.FromMinutes(n),
        [typeof(Currency)] = CurrencyOf,
        [typeof(Money)] = n => new Money(n, CurrencyOf(n)),
        [typeof(Period)] = n => Period.Create(s_start.AddMinutes(n), s_start.AddMinutes(n + 1)).Value,
        [typeof(DateRange)] = n => DateRange.Create(Day(n), Day(n + 1)).Value,
        [typeof(EmailAddress)] = n => EmailAddress.Create(SyntheticData.Email(n)).Value,
        [typeof(Percentage)] = n => Percentage.Create((n % 100) + 1).Value,
    }.ToFrozenDictionary();

    private int _count;

    private MementoValueFiller()
    {
    }

    /// <summary>Fills <paramref name="memento"/>, a new memento of the interface <paramref name="mementoType"/>.</summary>
    /// <param name="memento">The memento, usually a new instance of the data class that infrastructure declares for the interface.</param>
    /// <param name="mementoType">The memento interface; its members and those of the interfaces it inherits are filled.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="memento"/> or <paramref name="mementoType"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="YafAssertionException">
    /// A member has a type that is not filled, or a child collection has no factory method; the message names the member's path.
    /// </exception>
    public static void Fill(IEntityMemento memento, Type mementoType)
    {
        ArgumentNullException.ThrowIfNull(memento);
        ArgumentNullException.ThrowIfNull(mementoType);
        new MementoValueFiller().FillMemento(memento, mementoType, string.Empty);
    }

    private static DateOnly Day(int n) => DateOnly.FromDateTime(s_start.UtcDateTime).AddDays(n);

    private static Currency CurrencyOf(int n) => Currency.All[n % Currency.All.Count];

    private static TId TypedId<TId>(Guid value)
        where TId : struct, ITypedId<TId> => TId.From(value);

    private static IReadOnlyList<object> ElementsOf<TEnumeration>()
        where TEnumeration : Enumeration<TEnumeration> => Enumeration<TEnumeration>.All;

    private static MethodInfo Generic(string name, Type typeArgument) =>
        typeof(MementoValueFiller).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(typeArgument);

    // 02 §5, "Filled by": persistence sets the tenant, the stamps, the deletion and, from the subject key (05 §6), the erasure, so the
    // domain does not round-trip them.
    private static bool IsFilledByPersistence(PropertyInfo member) =>
        member.DeclaringType == typeof(ITenantOwnedMemento) || member.DeclaringType == typeof(IStampedMemento)
        || member.DeclaringType == typeof(ISoftDeletableMemento)
        || (member.DeclaringType == typeof(IDataSubjectOwnedMemento) && member.Name == nameof(IDataSubjectOwnedMemento.IsErased));

    private static Type? ChildOf(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IList<>)
        && typeof(IEntityMemento).IsAssignableFrom(type.GetGenericArguments()[0])
            ? type.GetGenericArguments()[0]
            : null;

    // A new child that a factory method of the memento creates, or null when the memento has none for the child's type.
    private static object? NewChild(object memento, IEnumerable<Type> contracts, Type childType) =>
        contracts.SelectMany(contract => contract.GetMethods())
            .FirstOrDefault(method => method.ReturnType == childType && method.GetParameters().Length == 0)
            ?.Invoke(memento, null);

    private static YafAssertionException Unfillable(string path, Type type) =>
        new($"Cannot give the member '{path}' a value: its type {Readable(type)} is none of the primitives, typed ids, enums, smart "
            + "enumerations and value objects of YAF.Domain.ValueObjects that are filled, nor a child collection with a factory method. "
            + "Round-trip this memento with MementoAssert.RoundTrips(entity, mementoFactory), from an entity with a value in every member.");

    // The type's name with its type arguments, such as IList<String> where Type.Name gives IList`1. A type nested in a generic type,
    // such as Holder<String>.Item, is generic but has no backtick in its name.
    private static string Readable(Type type) =>
        type.IsGenericType
            ? $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(Readable))}>"
            : type.Name;

    // Value number n wrapped into 1 to the type's largest value, for a type too small to hold every n; zero would be the default.
    private static int Wrapped(int n, Type type) =>
        Type.GetTypeCode(type) switch
        {
            TypeCode.SByte => ((n - 1) % sbyte.MaxValue) + 1,
            TypeCode.Byte => ((n - 1) % byte.MaxValue) + 1,
            TypeCode.Int16 => ((n - 1) % short.MaxValue) + 1,
            TypeCode.UInt16 or TypeCode.Char => ((n - 1) % ushort.MaxValue) + 1,
            _ => n,
        };

    private void FillMemento(object memento, Type mementoType, string path)
    {
        Type[] contracts = [mementoType, .. mementoType.GetInterfaces().OrderBy(contract => contract.FullName, StringComparer.Ordinal)];
        var members = contracts.SelectMany(contract => contract.GetProperties())
            .Where(member => !IsFilledByPersistence(member));
        foreach (var member in members)
        {
            var memberPath = path + member.Name;
            if (member.CanWrite)
            {
                var type = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
                member.SetValue(memento, ValueOf(type) ?? throw Unfillable(memberPath, type));
            }
            else if (ChildOf(member.PropertyType) is { } childType)
            {
                var child = NewChild(memento, contracts, childType) ?? throw Unfillable(memberPath, member.PropertyType);
                FillMemento(child, childType, memberPath + "[0].");
                var add = typeof(ICollection<>).MakeGenericType(childType).GetMethod(nameof(ICollection<>.Add))!;
                add.Invoke(member.GetValue(memento), [child]);
            }
        }
    }

    // Value number n of the type, or null when the type is not filled.
    private object? ValueOf(Type type)
    {
        var n = ++_count;
        if (type.IsEnum)
        {
            var defined = Enum.GetValues(type).Cast<object>().Where(value => !value.Equals(Enum.ToObject(type, 0))).ToArray();
            return defined.Length == 0 ? null : defined[n % defined.Length];
        }

        if (typeof(ITypedId).IsAssignableFrom(type))
        {
            return Generic(nameof(TypedId), type).Invoke(null, [new TestIds(n).NextGuid()]);
        }

        if (type.BaseType is { IsGenericType: true } baseType && baseType.GetGenericTypeDefinition() == typeof(Enumeration<>))
        {
            var elements = (IReadOnlyList<object>)Generic(nameof(ElementsOf), type).Invoke(null, null)!;
            return elements.Count == 0 ? null : elements[n % elements.Count];
        }

        // Type codes Boolean to Decimal: bool, char and the numbers, each of which converts from an int.
        return s_values.TryGetValue(type, out var value) ? value(n)
            : Type.GetTypeCode(type) is >= TypeCode.Boolean and <= TypeCode.Decimal
                ? Convert.ChangeType(Wrapped(n, type), type, CultureInfo.InvariantCulture)
                : null;
    }
}
