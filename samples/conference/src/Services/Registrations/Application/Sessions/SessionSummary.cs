using YAF.Core.Classification;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Sessions;

/// <summary>What Registrations keeps of a session Catalog published (16 §1.1).</summary>
/// <param name="SessionId">The session's id, as Registrations' own typed id.</param>
/// <param name="Title">The title, as the published programme shows it.</param>
/// <param name="StartsAt">When the session starts; <see langword="null"/> while it has no schedule.</param>
/// <param name="Capacity">How many attendees fit.</param>
public sealed partial record SessionSummary(SessionId SessionId, [property: PublicData] string Title, DateTimeOffset? StartsAt, int Capacity);
