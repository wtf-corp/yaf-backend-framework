using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Application.Registrations.GetRegistration;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Registrations.GetRegistration;

/// <summary>The registration read model of the application tests: responses in memory, by id (15 §3.1).</summary>
internal sealed class InMemoryRegistrationReadModel : IRegistrationReadModel
{
    private readonly Dictionary<RegistrationId, GetRegistrationResponse> _registrations = [];

    public void Add(GetRegistrationResponse registration) => _registrations.Add(registration.Id, registration);

    public ValueTask<GetRegistrationResponse?> GetAsync(RegistrationId id, CancellationToken ct) =>
        ValueTask.FromResult(_registrations.GetValueOrDefault(id));
}
