using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Registrations.SubmitRegistration;

/// <summary>The session summary read model of the application tests: summaries in memory, by session id (15 §3.1).</summary>
internal sealed class InMemorySessionSummaryReadModel : ISessionSummaryReadModel
{
    private readonly Dictionary<SessionId, SessionSummary> _summaries = [];

    public void Add(SessionSummary summary) => _summaries.Add(summary.SessionId, summary);

    public ValueTask<SessionSummary?> GetAsync(SessionId id, CancellationToken ct) => ValueTask.FromResult(_summaries.GetValueOrDefault(id));
}
