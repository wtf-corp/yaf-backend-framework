using Microsoft.EntityFrameworkCore;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Sessions;

/// <summary>
/// Keeps the session summaries in <c>session_summaries</c>. It only tracks the change; the unit of work saves it. The tenant filter and
/// row-level security limit it to the caller's tenant (05 §4).
/// </summary>
internal sealed class SessionSummaries(RegistrationsDbContext db) : ISessionSummaries
{
    public async ValueTask UpsertAsync(SessionSummary summary, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var row = await db.SessionSummaries.FirstOrDefaultAsync(stored => stored.SessionId == summary.SessionId.Value, ct).ConfigureAwait(false);
        if (row is null)
        {
            row = new SessionSummaryData { SessionId = summary.SessionId.Value };
            db.SessionSummaries.Add(row);
        }

        row.Title = summary.Title;
        row.StartsAt = summary.StartsAt;
        row.Capacity = summary.Capacity;
    }
}
