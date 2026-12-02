using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;

/// <summary>Reads one session.</summary>
/// <param name="Id">The session's id.</param>
#region query
[RequiresPermission("sessions", "view")]
public sealed record GetSessionQuery(SessionId Id) : IQuery<Result<GetSessionResponse>>;
#endregion
