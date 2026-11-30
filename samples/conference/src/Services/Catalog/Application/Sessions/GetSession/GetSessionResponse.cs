using YAF.Core.Classification;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;

/// <summary>The outcome of <see cref="GetSessionQuery"/>: the session as the published programme shows it.</summary>
/// <param name="Id">The session's id.</param>
/// <param name="Title">The title.</param>
/// <param name="Capacity">How many attendees fit.</param>
/// <param name="Format">The code of the session's format, for example <c>talk</c>.</param>
/// <param name="Price">The ticket price, in units of <paramref name="Currency"/>.</param>
/// <param name="Currency">The ISO 4217 code of the price's currency, for example <c>EUR</c>.</param>
public sealed record GetSessionResponse(
    SessionId Id,
    [property: PublicData] string Title,
    int Capacity,
    [property: PublicData] string Format,
    decimal Price,
    [property: PublicData] string Currency);
