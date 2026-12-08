using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.ListSpeakers;

/// <summary>
/// Reads one page of a session's speakers, ordered by family name and then by id, with their contact data in clear. A session the caller
/// cannot see, another tenant's among them, is not found.
/// </summary>
/// <param name="SessionId">The session's id.</param>
/// <param name="Offset">How many speakers to skip; a negative offset is taken as zero.</param>
/// <param name="Limit">How many speakers to return at most; clamped to [1, <see cref="MaxLimit"/>].</param>
#region query
[RequiresPermission("sessions", "view")]
public sealed record ListSpeakersQuery(SessionId SessionId, int Offset, int Limit) : IQuery<Result<ListSpeakersResponse>>
{
    /// <summary>The largest page the list returns.</summary>
    public const int MaxLimit = 100;
}
#endregion
