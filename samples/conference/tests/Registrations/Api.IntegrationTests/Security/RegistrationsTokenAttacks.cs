using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Security;

// The token attack suite on the Registrations API (09 §12 item 1; 15 §5; 09 §11): its ten tests, inherited, attack
// GET /api/v1/attendees/{id}, which needs attendees.view, on the collection's host, which runs in Development.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
[Control("S1")]
public sealed class RegistrationsTokenAttacks(RegistrationsApiHost host) : TokenAttacks<Program, RegistrationsDbContext>(host)
{
    protected override string ProtectedPath => $"/api/v1/attendees/{Guid.CreateVersion7()}";
}
