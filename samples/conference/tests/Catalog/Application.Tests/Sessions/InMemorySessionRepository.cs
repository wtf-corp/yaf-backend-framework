using YAF.Application.UnitOfWork;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions;

/// <summary>The session repository of the application tests: sessions in memory, by id (15 §3.1).</summary>
internal sealed class InMemorySessionRepository(IAggregateTracker tracker)
    : InMemoryRepository<Session, SessionId>(tracker, session => session.Id), ISessionRepository;
