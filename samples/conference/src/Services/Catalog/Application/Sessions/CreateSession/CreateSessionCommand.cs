using YAF.Application;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;

/// <summary>Creates a draft session, not yet scheduled when the input has no start and end.</summary>
/// <param name="Data">What the organiser entered; the same record is the body of the HTTP request.</param>
public sealed record CreateSessionCommand(CreateSessionCommand.Input Data) : ICommand<Result<CreateSessionResponse>>
{
    /// <summary>The input of the command, shared with the HTTP contract (04 §2).</summary>
    /// <param name="Title">The title, shown in the published programme; at most 200 characters.</param>
    /// <param name="Capacity">How many attendees fit, from 1 to 10 000.</param>
    /// <param name="Format">The code of the session's format, for example <c>talk</c>.</param>
    /// <param name="Price">The ticket price, in units of <paramref name="Currency"/>; not negative.</param>
    /// <param name="Currency">The ISO 4217 code of the price's currency, for example <c>EUR</c>.</param>
    /// <param name="StartsAt">When the session starts, or <see langword="null"/> while it is not scheduled.</param>
    /// <param name="EndsAt">When the session ends; given with <paramref name="StartsAt"/>, and not before it.</param>
    public sealed record Input(
        [property: PublicData] string Title,
        int Capacity,
        [property: PublicData] string Format,
        decimal Price,
        [property: PublicData] string Currency,
        DateTimeOffset? StartsAt = null,
        DateTimeOffset? EndsAt = null);
}
