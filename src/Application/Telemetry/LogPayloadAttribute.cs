namespace YAF.Application.Telemetry;

/// <summary>
/// Asks the telemetry step of the pipeline to log the request at <c>Debug</c> (event 1004 <c>Payload</c>), formatted through
/// <see cref="IRedactingFormatter"/>: each classified member is redacted by the host's policy and an unclassified one erased
/// (<c>11</c> §3). Without a registered formatter nothing is logged.
/// </summary>
/// <remarks>The marker is not inherited: a derived request declares its own.</remarks>
/// <example>
/// <code language="csharp">
/// [LogPayload]
/// [RequiresPermission("sessions", "manage")]
/// public sealed record PublishSessionCommand(SessionId Id) : ICommand&lt;Result&gt;;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class LogPayloadAttribute : Attribute;
