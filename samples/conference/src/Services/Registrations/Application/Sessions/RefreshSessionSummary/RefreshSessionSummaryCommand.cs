using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Registrations.Application.Sessions.RefreshSessionSummary;

/// <summary>
/// Keeps what Catalog last said about a session. Only the service itself sends it, from a consumer; no user may (06 §4).
/// </summary>
/// <param name="Summary">The session's summary, which is inserted or replaces the one kept.</param>
[SystemOnly]
public sealed record RefreshSessionSummaryCommand(SessionSummary Summary) : ICommand<Result>;
