using YAF.Core.Ids;

namespace YAF.Application.BusinessEvents;

/// <summary>
/// A business milestone (<c>05</c> §8): a dotted code such as <c>registration.confirmed</c>, the id of what it is about, and a data bag. The
/// code is a contract, like an error code: renaming it is a breaking change.
/// </summary>
/// <example>
/// <code language="csharp">
/// recorder.Record(new BusinessEvent("registration.confirmed", registration.Id, new { registration.TicketType }));
/// </code>
/// </example>
public sealed record BusinessEvent
{
    /// <summary>Creates a business event.</summary>
    /// <param name="code">The event's code: two or more lower-case segments joined by dots, each starting with a letter and holding letters,
    /// digits and underscores, such as <c>session.published</c>.</param>
    /// <param name="subjectId">The typed id of what the event is about, such as the session's, if any; the event keeps its value.</param>
    /// <param name="data">The event's data. Its classified values are redacted before it is stored.</param>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="code"/> is not a dotted code.</exception>
    public BusinessEvent(string code, ITypedId? subjectId = null, object? data = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (!IsDotted(code))
        {
            throw new ArgumentException(
                "A business event code is two or more lower-case segments joined by dots, such as session.published.", nameof(code));
        }

        Code = code;
        SubjectId = subjectId?.Value;
        Data = data;
    }

    /// <summary>Gets the event's dotted code, such as <c>registration.confirmed</c>.</summary>
    public string Code { get; }

    /// <summary>Gets the value of the typed id of what the event is about, if any.</summary>
    public Guid? SubjectId { get; }

    /// <summary>Gets the event's data, if any; its classified values are redacted before it is stored (<c>11</c> §3).</summary>
    public object? Data { get; }

    private static bool IsDotted(string code)
    {
        var segments = code.Split('.');
        return segments.Length >= 2 && segments.All(IsSegment);
    }

    private static bool IsSegment(string segment) =>
        segment.Length > 0 && char.IsAsciiLetterLower(segment[0]) && segment.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');
}
