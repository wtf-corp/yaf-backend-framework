using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CancelSession;

/// <summary>Cancels a published session, which tells the other contexts through <c>SessionCancelledV1</c> and <c>SessionCancelledV2</c>.</summary>
/// <param name="Id">The session's id.</param>
[RequiresPermission("sessions", "cancel")]
public sealed record CancelSessionCommand(SessionId Id) : ICommand<Result>;
