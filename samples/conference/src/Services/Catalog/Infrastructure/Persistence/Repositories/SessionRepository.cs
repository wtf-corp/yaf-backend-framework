using Microsoft.EntityFrameworkCore;
using YAF.Application.UnitOfWork;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Paging;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Repositories;

/// <summary>Stores sessions through their data class; the unit of work saves (05 §3).</summary>
#region repository
internal sealed class SessionRepository(CatalogDbContext db, IAggregateTracker tracker)
    : AggregateRepository<Session, SessionId, SessionData, Session.IMemento>(db, tracker), ISessionRepository
{
    // A session is restored with its speakers and its seats, each in the order of their ids, whatever order PostgreSQL returns rows in. The ids
    // are version 7, so that is the order of creation to the millisecond. Split queries read each table once, not their cross product.
    protected override IQueryable<SessionData> WithChildren(IQueryable<SessionData> source) =>
        source.Include(session => session.SpeakerRows.OrderBy(speaker => speaker.Id))
            .Include(session => session.SeatRows.OrderBy(seat => seat.Id))
            .AsSplitQuery();

    public ValueTask<IReadOnlyList<Session>> ListFinishedAsync(DateTimeOffset now, int limit, CancellationToken ct) =>
        ListAsync(new FinishedSessions(now), new Page(0, limit), ct);
}
#endregion
