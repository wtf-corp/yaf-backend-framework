using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.PublishSession;

/// <summary>Publishes a draft session, which makes it visible to everyone. The permission is privileged (04 §8).</summary>
/// <param name="Id">The session's id.</param>
#region command
[RequiresPermission("sessions", "publish")]
public sealed record PublishSessionCommand(SessionId Id) : ICommand<Result>;
#endregion
