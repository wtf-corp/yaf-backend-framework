using YAF.Application.UnitOfWork;
using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Repositories;

/// <summary>Stores sessions through their data class; the unit of work saves (05 §3).</summary>
#region repository
internal sealed class SessionRepository(CatalogDbContext db, IAggregateTracker tracker)
    : AggregateRepository<Session, SessionId, SessionData, Session.IMemento>(db, tracker), ISessionRepository
{
    // A session has no children yet.
    protected override IQueryable<SessionData> WithChildren(IQueryable<SessionData> source) => source;
}
#endregion
