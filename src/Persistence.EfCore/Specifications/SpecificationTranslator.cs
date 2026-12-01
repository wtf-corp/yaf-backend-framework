using System.Linq.Expressions;
using System.Reflection;
using YAF.Domain.Specifications;

namespace YAF.Persistence.EfCore.Specifications;

/// <summary>
/// Rewrites a specification written against a memento interface into a condition on the data class that implements it, so that EF Core can
/// translate it into a store query.
/// </summary>
/// <remarks>
/// The rewrite replaces the parameter and maps each member of the interface to the data class's public property of the same name and type.
/// Typed members keep their type, so a specification compares a status with the enumeration value and EF Core applies the member's
/// converter. A member the data class implements explicitly, such as a child collection, has no such public property and fails the
/// translation. The check is by reflection, not against the EF Core model: a public property the model ignores passes the translation and
/// fails when EF Core runs the query.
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
    /// The specification reads a member that is not a public property of <typeparamref name="TData"/> with the same name and type; the
    /// message names the member.
    /// </exception>
    public static Expression<Func<TData, bool>> Translate<TMemento, TData>(Specification<TMemento> specification)
        where TData : TMemento
    {
        ArgumentNullException.ThrowIfNull(specification);
        var expression = specification.ToExpression();
        var parameter = Expression.Parameter(typeof(TData), expression.Parameters[0].Name);
        var body = new MemberRewriter(expression.Parameters[0], parameter).Visit(expression.Body);
        return Expression.Lambda<Func<TData, bool>>(body, parameter);
    }

    // Replaces the memento parameter with the data parameter, and each member read on it with the data class's property.
    private sealed class MemberRewriter(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression != from)
            {
                return base.VisitMember(node);
            }

            var property = to.Type.GetProperty(node.Member.Name, BindingFlags.Public | BindingFlags.Instance);
            return property is { CanRead: true } && property.PropertyType == node.Type
                ? Expression.Property(to, property)
                : throw new NotSupportedException(
                    $"The member '{node.Member.DeclaringType?.Name}.{node.Member.Name}' is not a public property of '{to.Type.Name}' "
                    + "with the same type, so the specification cannot be translated into a store query.");
        }

        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
