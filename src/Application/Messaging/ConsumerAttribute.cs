namespace YAF.Application.Messaging;

/// <summary>
/// Gives an <see cref="IIntegrationEventHandler{TEvent}"/> a stable consumer name, the key of its rows in <c>yaf_inbox</c> (<c>06</c> §4).
/// Without it the name is the handler's type name; with it the handler can be renamed or moved safely.
/// </summary>
/// <remarks>The marker is not inherited: a derived handler declares its own.</remarks>
/// <example>
/// <code language="csharp">
/// [Consumer("catalog.reserve-seat")]
/// internal sealed class ReserveSeatOnRegistration(ISessionRepository sessions) : IIntegrationEventHandler&lt;RegistrationSubmittedV1&gt;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class ConsumerAttribute : Attribute
{
    /// <summary>Initializes a new instance.</summary>
    /// <param name="name">The consumer name, for example <c>catalog.reserve-seat</c>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public ConsumerAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Gets the consumer name.</summary>
    public string Name { get; }
}
