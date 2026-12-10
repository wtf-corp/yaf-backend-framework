using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;

/// <summary>
/// Reads one page of the attendees visible to the caller, ordered by family name and then by id, with their contact data in clear.
/// </summary>
/// <param name="Offset">How many attendees to skip; a negative offset is taken as zero.</param>
/// <param name="Limit">How many attendees to return at most; clamped to [1, <see cref="MaxLimit"/>].</param>
[RequiresPermission("attendees", "view")]
public sealed record ListAttendeesQuery(int Offset, int Limit) : IQuery<Result<ListAttendeesResponse>>
{
    /// <summary>The largest page the list returns.</summary>
    public const int MaxLimit = 100;
}
