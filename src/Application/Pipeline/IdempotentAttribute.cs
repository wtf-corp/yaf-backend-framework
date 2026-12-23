namespace YAF.Application.Pipeline;

/// <summary>
/// Makes a command idempotent under the key its caller sends, over HTTP the <c>Idempotency-Key</c> header of a <c>POST</c>: inside the
/// command's transaction the pipeline claims the key, returns the stored result of an earlier run without the handler, or stores the
/// handler's success so that it commits with the change (<see cref="Idempotency.IIdempotencyStore"/>). A command sent without a key runs
/// as any other.
/// </summary>
/// <remarks>
/// The service needs an <see cref="Idempotency.IIdempotencyStore"/>, and the command a transaction: a request also marked
/// <see cref="NoTransactionAttribute"/> is refused at startup. The marker is not inherited: a derived request declares its own.
/// </remarks>
/// <example>
/// <code language="csharp">
/// [Idempotent]
/// [RequiresPermission("registrations", "submit")]
/// public sealed record SubmitRegistrationCommand(SessionId Session) : ICommand&lt;Result&lt;RegistrationId&gt;&gt;;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class IdempotentAttribute : Attribute;
