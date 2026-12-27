namespace YAF.Http.Controllers;

/// <summary>
/// Names the request a controller action dispatches, where the generator cannot find it in the action's <c>Send</c> call (<c>08</c> §2):
/// the action's edge check is then derived from that request type's marker, as for any other action. It wins over the generated registry.
/// </summary>
/// <example>
/// <code language="csharp">
/// [HttpPost("{sessionId}/publish")]
/// [Dispatches(typeof(PublishSessionCommand))]
/// public Task&lt;IActionResult&gt; Publish(SessionId sessionId, CancellationToken ct) => Send(Build(sessionId), ct);
/// </code>
/// </example>
/// <param name="request">The type of the request the action sends.</param>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class DispatchesAttribute(Type request) : Attribute
{
    /// <summary>Gets the type of the request the action sends.</summary>
    public Type Request { get; } = request ?? throw new ArgumentNullException(nameof(request));
}
