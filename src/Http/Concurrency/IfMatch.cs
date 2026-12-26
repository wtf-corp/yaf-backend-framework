using YAF.Domain;

namespace YAF.Http.Concurrency;

/// <summary>
/// The version a client sent in <c>If-Match</c>: one quoted strong entity tag, the <c>ETag</c> that a <c>GET</c> of the resource returned
/// (<c>08</c> §3). It binds from the header in both HTTP styles through <see cref="TryParse"/>; a weak tag (<c>W/"…"</c>), <c>*</c>, a list
/// or any other value is a malformed request, <see cref="HttpErrors.MalformedRequest"/>.
/// </summary>
/// <remarks>
/// The handler compares <see cref="Version"/> with the aggregate's (<see cref="AggregateVersion.Matches"/>) and returns
/// <c>core.concurrency.version_mismatch</c> when they differ.
/// </remarks>
/// <example>
/// <code language="csharp">
/// app.MapPut("/sessions/{sessionId}", ([FromHeader(Name = "If-Match")] IfMatch ifMatch, RenameBody body, ...) => ...)
///     .Dispatches&lt;RenameSessionCommand&gt;();
/// </code>
/// </example>
public readonly record struct IfMatch
{
    private IfMatch(AggregateVersion version) => Version = version;

    /// <summary>Gets the version the client expects the aggregate to have.</summary>
    public AggregateVersion Version { get; }

    /// <summary>Reads an <c>If-Match</c> value: a version's <see cref="Guid"/> in the format <c>"N"</c>, in double quotes.</summary>
    /// <param name="value">The header's value.</param>
    /// <param name="result">The version the value holds; <see langword="default"/> when the value is not one quoted strong tag.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> is one quoted strong tag of a version.</returns>
    public static bool TryParse(string? value, out IfMatch result)
    {
        result = default;
        if (value is null || value.Length < 3 || value[0] != '"' || value[^1] != '"'
            || !Guid.TryParseExact(value.AsSpan(1, value.Length - 2), "N", out var version))
        {
            return false;
        }

        result = new(AggregateVersion.From(version));
        return true;
    }
}
