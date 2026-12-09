namespace YAF.Core.Messaging;

/// <summary>
/// Marks an integration event contract: a message one service publishes for others. The type also carries an
/// <see cref="IntegrationEventAttribute"/>, whose name and version give the type name on the wire.
/// </summary>
/// <remarks>
/// Contracts live in <c>&lt;App&gt;.Contracts.&lt;Context&gt;</c> projects with no dependency other than <c>YAF.Core</c>, and hold
/// primitives and ids, no domain types. A changed contract is a new type (<c>…V2</c>) next to the old one.
/// </remarks>
/// <example>
/// <code language="csharp">
/// [IntegrationEvent("conference.catalog.session-published", version: 1)]
/// public sealed record SessionPublishedV1(Guid SessionId, string Title, DateTimeOffset StartsAt, int Capacity)
///     : IIntegrationEvent;
/// </code>
/// </example>
public interface IIntegrationEvent;
