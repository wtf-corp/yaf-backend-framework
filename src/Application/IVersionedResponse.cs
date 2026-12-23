using YAF.Domain;

namespace YAF.Application;

/// <summary>
/// A response that carries the version of the aggregate it was read from. The HTTP layer writes <see cref="Version"/> as the strong
/// <c>ETag</c> of a single-resource <c>GET</c> and answers a matching <c>If-None-Match</c> with <c>304</c>.
/// </summary>
/// <example>
/// <code language="csharp">
/// public sealed record SessionDetails(SessionId Id, string Title, AggregateVersion Version) : IVersionedResponse;
/// </code>
/// </example>
public interface IVersionedResponse
{
    /// <summary>Gets the version of the aggregate when the response was read; the HTTP layer writes it as the <c>ETag</c>.</summary>
    AggregateVersion Version { get; }
}
