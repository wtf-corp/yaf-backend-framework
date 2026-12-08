using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using YAF.Application.Security.Protection;
using YAF.Domain.Specifications;
using YAF.Domain.ValueObjects;
using YAF.Infrastructure.Cryptography;

namespace YAF.Persistence.EfCore.Specifications;

/// <summary>
/// Rewrites a specification written against a memento interface into a condition on the data class that implements it, so that EF Core can
/// translate it into a store query.
/// </summary>
/// <remarks>
/// <para>
/// The rewrite replaces the parameter and maps each member of the interface to the data class's public property of the same name and type.
/// Typed members keep their type, so a specification compares a status with the enumeration value and EF Core applies the member's
/// converter. A member the data class implements explicitly, such as a child collection, has no such public property and fails the
/// translation. The check is by reflection, not against the EF Core model: a public property the model ignores passes the translation and
/// fails when EF Core runs the query.
/// </para>
/// <para>
/// A protected member (<c>05</c> §6), one the data class stores as <c>EmailProtected</c>, has no clear value in the store. The overload with
/// an <see cref="ILookupHasher"/> rewrites an equality on a <c>[Searchable]</c> one, <c>x.Email == value</c>, to a comparison of its hash
/// column, <c>EmailHash</c>, with every hash of <see cref="ILookupHasher.Candidates"/>, so a row hashed under an older key of the
/// <c>lookup</c> ring is found too. Any other use of a protected member fails the translation.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// Expression&lt;Func&lt;SessionData, bool&gt;&gt; filter = SpecificationTranslator.Translate&lt;Session.IMemento, SessionData&gt;(new OpenSessions(now));
/// bool any = await db.Set&lt;SessionData&gt;().AnyAsync(filter, ct);
/// </code>
/// </example>
public static class SpecificationTranslator
{
    /// <summary>Returns the condition of <paramref name="specification"/> as a lambda over <typeparamref name="TData"/>.</summary>
    /// <typeparam name="TMemento">The memento interface the specification is written against.</typeparam>
    /// <typeparam name="TData">The data class that implements <typeparamref name="TMemento"/>.</typeparam>
    /// <param name="specification">The specification to translate.</param>
    /// <returns>A lambda with one parameter of type <typeparamref name="TData"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="specification"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">
    /// The specification reads a member that is not a public property of <typeparamref name="TData"/> with the same name and type, or a
    /// protected member; the message names the member, and for an equality on a <c>[Searchable]</c> member also the overload with an
    /// <see cref="ILookupHasher"/>.
    /// </exception>
    public static Expression<Func<TData, bool>> Translate<TMemento, TData>(Specification<TMemento> specification)
        where TData : TMemento
        => Rewrite<TMemento, TData>(specification, lookupHasher: null);

    /// <summary>
    /// Returns the condition of <paramref name="specification"/> as a lambda over <typeparamref name="TData"/>, with each equality on a
    /// <c>[Searchable]</c> member compared through its hash column.
    /// </summary>
    /// <typeparam name="TMemento">The memento interface the specification is written against.</typeparam>
    /// <typeparam name="TData">The data class that implements <typeparamref name="TMemento"/>.</typeparam>
    /// <param name="specification">The specification to translate.</param>
    /// <param name="lookupHasher">
    /// The hasher of the <c>lookup</c> ring, asked for the candidates of each compared value; asked for nothing when the specification
    /// compares no <c>[Searchable]</c> member.
    /// </param>
    /// <returns>A lambda with one parameter of type <typeparamref name="TData"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="specification"/> or <paramref name="lookupHasher"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The specification reads a member that is not a public property of <typeparamref name="TData"/> with the same name and type, or uses a
    /// protected member other than in an equality of a <c>[Searchable]</c> member with a constant or a captured value; the message names the
    /// member.
    /// </exception>
    public static Expression<Func<TData, bool>> Translate<TMemento, TData>(Specification<TMemento> specification, ILookupHasher lookupHasher)
        where TData : TMemento
    {
        ArgumentNullException.ThrowIfNull(lookupHasher);
        return Rewrite<TMemento, TData>(specification, lookupHasher);
    }

    private static Expression<Func<TData, bool>> Rewrite<TMemento, TData>(Specification<TMemento> specification, ILookupHasher? lookupHasher)
        where TData : TMemento
    {
        ArgumentNullException.ThrowIfNull(specification);
        var expression = specification.ToExpression();
        var parameter = Expression.Parameter(typeof(TData), expression.Parameters[0].Name);
        var body = new MemberRewriter(expression.Parameters[0], parameter, lookupHasher).Visit(expression.Body);
        return Expression.Lambda<Func<TData, bool>>(body, parameter);
    }

    // Replaces the memento parameter with the data parameter, and each member read on it with the data class's property. An equality on a
    // searchable member becomes a comparison of its hash column with the candidates; any other read of a protected member is refused.
    private sealed class MemberRewriter(ParameterExpression from, ParameterExpression to, ILookupHasher? lookupHasher) : ExpressionVisitor
    {
        protected override Expression VisitBinary(BinaryExpression node)
        {
            var (member, value) = node.NodeType is not ExpressionType.Equal ? (null, null)
                : ProtectedMember(node.Left) is { } left ? (left, node.Right)
                : ProtectedMember(node.Right) is { } right ? (right, node.Left)
                : (null, null);
            if (member is null || value is null)
            {
                return base.VisitBinary(node);
            }

            var hash = to.Type.GetProperty(member.Name + "Hash", BindingFlags.Public | BindingFlags.Instance);
            if (hash?.PropertyType != typeof(string))
            {
                throw Refused(member, "is protected and not [Searchable], so no store query can compare it");
            }

            if (lookupHasher is null)
            {
                throw Refused(member, $"is [Searchable], and only the overload of Translate with an {nameof(ILookupHasher)} compares its hash");
            }

            if (new ParameterFinder(from).Finds(value))
            {
                throw Refused(member, "is compared with a value that reads the specification's parameter, not a constant or a captured value");
            }

            var column = Expression.Property(to, hash);
            var compared = Expression.Lambda<Func<object?>>(Expression.Convert(value, typeof(object))).Compile(preferInterpretation: true)();
            return Clear(member, compared) is { } clear
                ? Expression.Call(
                    typeof(Enumerable),
                    nameof(Enumerable.Contains),
                    [typeof(string)],
                    Expression.Field(
                        Expression.Constant(new CandidateHashes(lookupHasher.Candidates(clear).ToArray())),
                        nameof(CandidateHashes.Hashes)),
                    column)
                : Expression.Equal(column, Expression.Constant(null, typeof(string)));
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression != from)
            {
                return base.VisitMember(node);
            }

            if (IsProtected(node.Member))
            {
                throw Refused(node.Member, "is protected, and a store query can only compare a [Searchable] one for equality");
            }

            var property = to.Type.GetProperty(node.Member.Name, BindingFlags.Public | BindingFlags.Instance);
            return property is { CanRead: true } && property.PropertyType == node.Type
                ? Expression.Property(to, property)
                : throw new NotSupportedException(
                    $"The member '{node.Member.DeclaringType?.Name}.{node.Member.Name}' is not a public property of '{to.Type.Name}' "
                    + "with the same type, so the specification cannot be translated into a store query.");
        }

        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;

        // The clear text of a compared value, as the generated IProtectedData code converts it to bytes and the protector hashes it.
        private static string? Clear(MemberInfo member, object? value) => value switch
        {
            null => null,
            string text => text,
            EmailAddress email => email.Value,
            Currency currency => currency.Code,
            Percentage percentage => percentage.Value.ToString(CultureInfo.InvariantCulture),
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            _ => throw Refused(member, "has a type whose lookup hash cannot be computed"),
        };

        private static NotSupportedException Refused(MemberInfo member, string reason) => new(
            $"The member '{member.DeclaringType?.Name}.{member.Name}' {reason}, so the specification cannot be translated into a store query.");

        // The protected member of the memento parameter that an operand reads, possibly converted.
        private MemberInfo? ProtectedMember(Expression operand)
        {
            while (operand is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
            {
                operand = convert.Operand;
            }

            return operand is MemberExpression { Member: var member } read && read.Expression == from && IsProtected(member) ? member : null;
        }

        // A protected member X has the storage shape of 05 §6 on a data class with protected fields: the generated stored text XProtected.
        private bool IsProtected(MemberInfo member)
            => typeof(IProtectedData).IsAssignableFrom(to.Type)
                && to.Type.GetProperty(member.Name + "Protected", BindingFlags.Public | BindingFlags.Instance)?.PropertyType == typeof(string);
    }

    // Holds the candidate hashes of one compared value. EF Core sends an array read through a member of a closure object as a parameter;
    // a constant array it would inline into the SQL, where the database's logs and plan cache would hold the hashes (research §2 of 0024).
    private sealed class CandidateHashes(string[] hashes)
    {
        public readonly string[] Hashes = hashes;
    }

    // Finds whether an expression reads the memento parameter.
    private sealed class ParameterFinder(ParameterExpression parameter) : ExpressionVisitor
    {
        private bool _found;

        public bool Finds(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            _found |= node == parameter;
            return node;
        }
    }
}
