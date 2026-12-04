using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Tests.GetSession;

/// <summary>The session read model of the application tests: responses in memory, by id (15 §3.1).</summary>
internal sealed class InMemorySessionReadModel : ISessionReadModel
{
    private readonly Dictionary<SessionId, GetSessionResponse> _sessions = [];

    public void Add(GetSessionResponse session) => _sessions.Add(session.Id, session);

    public ValueTask<GetSessionResponse?> GetAsync(SessionId id, CancellationToken ct) =>
        ValueTask.FromResult(_sessions.GetValueOrDefault(id));

    public ValueTask<int> CountAsync(CancellationToken ct) => ValueTask.FromResult(_sessions.Count);

    // The responses carry no status, so no session here is published.
    public ValueTask<IReadOnlyList<GetSessionResponse>> ListPublishedAsync(int offset, int limit, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<GetSessionResponse>>([]);
}
