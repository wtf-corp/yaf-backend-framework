using Microsoft.EntityFrameworkCore;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

namespace YAF.Samples.Conference.Registrations.Infrastructure.ReadModels;

/// <summary>
/// Reads session summaries for the queries, with projections that track nothing (05 §3). The tenant filter and row-level security limit
/// it to the caller's tenant (05 §4).
/// </summary>
internal sealed class SessionSummaryReadModel(RegistrationsDbContext db) : ISessionSummaryReadModel
{
    public async ValueTask<SessionSummary?> GetAsync(SessionId id, CancellationToken ct)
    {
        var row = await db.SessionSummaries.AsNoTracking()
            .Where(summary => summary.SessionId == id.Value)
            .Select(summary => new { summary.Title, summary.StartsAt, summary.Capacity })
            .SingleOrDefaultAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : new SessionSummary(id, row.Title, row.StartsAt, row.Capacity);
    }
}
