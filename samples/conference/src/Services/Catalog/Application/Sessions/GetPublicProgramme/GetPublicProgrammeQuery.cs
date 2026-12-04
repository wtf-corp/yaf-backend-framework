using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.GetPublicProgramme;

/// <summary>
/// Reads one page of the tenant's public programme: its published sessions, ordered by title and then by id. Anyone may send it, without
/// a token (16 §3); the tenant is the one the request names, and the store shows only that tenant's sessions.
/// </summary>
/// <param name="Offset">How many sessions to skip; a negative offset is taken as zero.</param>
/// <param name="Limit">How many sessions to return at most; clamped to [1, <see cref="MaxLimit"/>].</param>
#region query
[AllowAnonymousRequest]
public sealed record GetPublicProgrammeQuery(int Offset, int Limit) : IQuery<Result<GetPublicProgrammeResponse>>
{
    /// <summary>The largest page the programme returns.</summary>
    public const int MaxLimit = 100;
}
#endregion
