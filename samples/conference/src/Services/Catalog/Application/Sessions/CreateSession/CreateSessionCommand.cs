using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;

/// <summary>Creates a draft session, not yet scheduled. Its members are the input, and the body of the HTTP request (04 §2).</summary>
/// <param name="Title">The title, shown in the published programme; at most 200 characters.</param>
/// <param name="Capacity">How many attendees fit, from 1 to 10 000.</param>
/// <param name="Format">The code of the session's format, for example <c>talk</c>.</param>
/// <param name="Price">The ticket price, in units of <paramref name="Currency"/>; not negative.</param>
/// <param name="Currency">The ISO 4217 code of the price's currency, for example <c>EUR</c>.</param>
#region command
[RequiresPermission("sessions", "manage")]
public sealed record CreateSessionCommand(
    [property: PublicData] string Title,
    int Capacity,
    [property: PublicData] string Format,
    decimal Price,
    [property: PublicData] string Currency) : ICommand<Result<CreateSessionResponse>>;
#endregion
