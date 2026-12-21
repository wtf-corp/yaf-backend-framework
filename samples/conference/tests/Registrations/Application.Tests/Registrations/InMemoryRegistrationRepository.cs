using YAF.Application.UnitOfWork;
using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Registrations;

/// <summary>The registration repository of the application tests: registrations in memory, by id (15 §3.1).</summary>
internal sealed class InMemoryRegistrationRepository(IAggregateTracker tracker)
    : InMemoryRepository<Registration, RegistrationId>(tracker, registration => registration.Id), IRegistrationRepository
{
    public ValueTask<IReadOnlyList<RegistrationId>> ListOpenOfSessionAsync(
        SessionId sessionId, RegistrationId? after, int limit, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<RegistrationId>>(
        [
            .. Stored
                .Where(registration => registration.SessionId == sessionId
                    && registration.Status is RegistrationStatus.Pending or RegistrationStatus.Confirmed)
                .Select(registration => registration.Id)
                .Where(id => after is not { } last || id.Value.CompareTo(last.Value) > 0)
                .OrderBy(id => id.Value)
                .Take(limit),
        ]);
}
