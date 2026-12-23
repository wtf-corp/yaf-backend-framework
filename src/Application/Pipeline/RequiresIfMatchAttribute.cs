namespace YAF.Application.Pipeline;

/// <summary>
/// Requires the client to send the version it read: the HTTP layer refuses a <c>PUT</c>, <c>PATCH</c> or <c>DELETE</c> that dispatches
/// the marked request without an <c>If-Match</c> header. The handler still compares the version it receives with the aggregate's
/// (<see cref="Domain.AggregateVersion.Matches"/>) and returns <see cref="Errors.ApplicationErrors.VersionMismatch"/> when they differ.
/// </summary>
/// <remarks>The marker is not inherited: a derived request declares its own.</remarks>
/// <example>
/// <code language="csharp">
/// [RequiresIfMatch]
/// [RequiresPermission("sessions", "manage")]
/// public sealed record RenameSessionCommand(SessionId Id, string Title, AggregateVersion Expected) : ICommand&lt;Result&gt;;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RequiresIfMatchAttribute : Attribute;
