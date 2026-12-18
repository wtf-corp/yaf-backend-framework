using YAF.Application.UnitOfWork;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions;

/// <summary>The session repository of the application tests: sessions in memory, by id (15 §3.1).</summary>
internal sealed class InMemorySessionRepository(IAggregateTracker tracker)
    : InMemoryRepository<Session, SessionId>(tracker, session => session.Id), ISessionRepository
{
    // Each session is found by its id, which tracks it, as the store's list does.
    public async ValueTask<IReadOnlyList<Session>> ListFinishedAsync(DateTimeOffset now, int limit, CancellationToken ct)
    {
        var finished = new List<Session>();
        foreach (var session in Stored
            .Where(session => session.Status == SessionStatus.Published && session.Schedule is { } schedule && schedule.End <= now)
            .OrderBy(session => session.Id.Value)
            .Take(limit)
            .ToList())
        {
            finished.Add((await FindAsync(session.Id, ct).ConfigureAwait(false))!);
        }

        return finished;
    }
}
