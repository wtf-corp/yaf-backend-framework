using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Contracts.Catalog;

namespace YAF.Samples.Conference.Registrations.Application.Sessions.GetSessionSummary;

/// <summary>
/// Reads the summary Registrations keeps of one session Catalog published. A session the caller cannot see, another tenant's among them,
/// is not found.
/// </summary>
/// <param name="Id">The session's id, as Catalog's contracts carry it.</param>
[RequiresPermission("sessions", "view")]
public sealed record GetSessionSummaryQuery(SessionId Id) : IQuery<Result<SessionSummary>>;
