namespace YAF.Application.Pipeline;

/// <summary>
/// Runs a command without a unit of work: the unit-of-work step of the pipeline (<see cref="UnitOfWorkMiddleware{TRequest, TResult}"/>)
/// passes it to the next step directly, so nothing the handler writes commits together and no domain event round runs before a commit.
/// On a query the marker changes nothing.
/// </summary>
/// <remarks>The marker is not inherited: a derived request declares its own.</remarks>
/// <example>
/// <code language="csharp">
/// [NoTransaction]
/// [SystemOnly]
/// public sealed record SendRemindersCommand : ICommand&lt;Result&gt;;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class NoTransactionAttribute : Attribute;
